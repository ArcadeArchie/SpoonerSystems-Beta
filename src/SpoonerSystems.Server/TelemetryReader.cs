using System.Text.Json;
using Grpc.Core;
using Grpc.Net.Client;
using Sc.Game.Telemetry.V1;

namespace SpoonerSystems.Server;

internal sealed class TelemetryReader(TelemetryLink link, Dashboard state, LandingData landing, LogData data)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var (targets, headers, changed, refusal) = link.Settings();
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(changed, token);
            foreach (var address in targets)
            {
                if (attempt.IsCancellationRequested) break;
                using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(2) };
                using var channel = GrpcChannel.ForAddress($"http://{address}", new GrpcChannelOptions { HttpHandler = handler });
                var client = new GameTelemetryService.GameTelemetryServiceClient(channel);
                try
                {
                    // A non-game HTTP service on a candidate port must not block fallback forever.
                    using var firstFrame = CancellationTokenSource.CreateLinkedTokenSource(attempt.Token);
                    firstFrame.CancelAfter(TimeSpan.FromSeconds(5));
                    using var call = client.TelemetryStream(new TelemetryStreamRequest(), headers, cancellationToken: firstFrame.Token);
                    var flight = new FlightEstimator(landing);
                    var tracked = new TrackedContract(data);
                    bool connected = false;
                    await foreach (var frame in call.ResponseStream.ReadAllAsync(firstFrame.Token))
                    {
                        firstFrame.Token.ThrowIfCancellationRequested();
                        if (!connected)
                        {
                            firstFrame.CancelAfter(Timeout.InfiniteTimeSpan);
                            state.Connection("connected", address);
                            link.SetSession(new(client, headers, firstFrame.Token));
                            connected = true;
                        }
                        var values = new Dictionary<string, object>();
                        if (frame.Actor != null) values["actor"] = ActorData.From(frame.Actor, tracked);
                        object? hop = null;
                        if (frame.Vehicle?.State is { } ship)
                        {
                            flight.Update(ship);
                            values["vehicle"] = Telemetry.Vehicle(ship, flight);
                            hop = flight.Hop;
                        }
                        if (frame.Game != null) values["game"] = Telemetry.Game(frame.Game);
                        if (frame.Weapons != null) values["weapons"] = Telemetry.Weapons(frame.Weapons);
                        var events = frame.Events?.Events.Select(e => Telemetry.Label(e.Type)).OfType<string>() ?? [];
                        state.Frame(values, events, frame.Header != null || frame.Game != null, hop, frame.Game?.Debug?.Fps);
                    }
                    state.Connection("waiting");
                }
                catch (OperationCanceledException) { state.Connection("waiting"); }
                catch (RpcException ex)
                {
                    bool refused = ex.StatusCode is StatusCode.Unauthenticated or StatusCode.PermissionDenied or StatusCode.ResourceExhausted;
                    state.Connection("waiting", message: refused ? refusal : null);
                    if (refused) break;
                }
                finally { link.SetSession(null); }
            }
            try { await Task.Delay(TimeSpan.FromSeconds(3), attempt.Token); }
            catch (OperationCanceledException) when (changed.IsCancellationRequested) { }
        }
    }
}

internal sealed record ActorData(string? Locomotion, string? Role, string Seat, string? Operator,
    long? Uec, uint Crimestat, string Name, IEnumerable<string>? Location, IEnumerable<string>? PlaceIds,
    string? Jurisdiction, bool? Armistice, object? Vitals, object? Env, object? Contract, bool HasContractField)
{
    public static ActorData From(ActorFrame actor, TrackedContract tracked)
    {
        var s = actor.State ?? new ActorState();
        var v = actor.Vitals;
        var env = actor.Environment;
        var c = tracked.Read(s.TrackedContract);
        var loc = s.Location;
        static object? GaugeData(Gauge? g) => g == null ? null : new { cur = g.Current, max = g.Max };
        return new(Telemetry.Label(s.Locomotion), Telemetry.Label(s.CrewRole), s.SeatName,
            Telemetry.Label(s.OperatorMode), s.UecBalance == 0 ? null : s.UecBalance, s.CrimeStat, s.PlayerName,
            loc?.Hierarchy.Select(h => h.DisplayName), loc?.Hierarchy.Select(h => h.Id),
            loc?.Jurisdiction?.DisplayName, loc?.ArmisticeZone,
            v == null ? null : new
            {
                health = GaugeData(v.Health), oxygen = GaugeData(v.Oxygen), hunger = GaugeData(v.Hunger),
                thirst = GaugeData(v.Thirst), bodyTemp = GaugeData(v.BodyTemperature),
                v.HeartRate, v.Gravity, v.Pressure, intox = v.IntoxicationLevel
            },
            env == null ? null : new { temp = env.ExternalTemperature, radiation = env.AmbientRadiationRate,
                                      breathable = env.BreathableAtmosphere },
            c == null || (c.Title == "" && c.ContractId == "") ? null : new
            {
                id = c.ContractId, c.Title, giver = c.GiverName, objective = c.CurrentObjective?.Text ?? "",
                done = c.ObjectivesCompleted, total = c.ObjectivesTotal, endsAt = c.EndsAtUnixMs
            }, s.TrackedContract != null);
    }
}

internal static class Telemetry
{
    public static string? Label<T>(T value) where T : struct, Enum =>
        Convert.ToInt32(value) == 0 || !Enum.IsDefined(value) ? null :
            JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());

    public static object Game(GameFrame game)
    {
        var d = game.Debug;
        return new
        {
            state = Label(game.State), game.MenuOpen, mode = game.GameMode, fps = Reading(d?.Fps),
            ping = Reading(d?.Network?.PingMs), shard = d?.HasShardName == true ? d.ShardName : null,
            serverFps = Reading(d?.Server?.Fps),
            ut = d?.UniverseTimeUnixMs is > 0 ? d.UniverseTimeUnixMs.ToString() : null,
            sMin = Reading(d?.Server?.MinFrameTimeMs), sMax = Reading(d?.Server?.MaxFrameTimeMs),
            hitches = Reading(d?.Server?.HitchCount),
            loss = Reading(d?.Network?.PacketLossPercent), netIn = Reading(d?.Network?.BitsPerSecondIn),
            netOut = Reading(d?.Network?.BitsPerSecondOut), frameMs = Reading(d?.FrameTimeMs),
            mainMs = Reading(d?.MainThreadMs), renderMs = Reading(d?.RenderThreadMs),
            gpuMs = d?.HasGpuMs == true ? d.GpuMs : (float?)null,
            vram = new[] { Reading(d?.Vram?.UsedMb), Reading(d?.Vram?.BudgetMb) }
        };
    }

    // The original protobuf-to-JSON conversion omits default-valued non-optional scalars.
    private static T? Reading<T>(T? value) where T : struct =>
        EqualityComparer<T>.Default.Equals(value.GetValueOrDefault(), default) ? null : value;

    public static object Weapons(WeaponsFrame w)
    {
        var cm = new Dictionary<string, uint>();
        foreach (var entry in w.Countermeasures) cm[Label(entry.Type) ?? "?"] = entry.Amount;
        var s = w.Settings;
        return new
        {
            preset = w.PresetIndex, w.PresetName, cm,
            list = w.Weapons.Select(x => new { x.Name, powered = x.IsPowered, ready = x.ReadyToFire, inPreset = x.ContainedInPreset }),
            gimbalsLocked = s?.GimbalsLocked ?? false,
            settings = s == null ? null : new
            {
                precision_lines = s.PrecisionLines, staggered_fire = s.StaggeredFire, use_lag_pips = s.UseLagPips,
                use_single_pips = s.UseSinglePips, use_fading_pips = s.UseFadingPips, magnified_ui = s.MagnifiedUi,
                fallback_convergence_distance = s.FallbackConvergenceDistance, gimbals_locked = s.GimbalsLocked
            }
        };
    }

    public static object Vehicle(VehicleState s, FlightEstimator estimate)
    {
        var a = s.Annunciators;
        var q = s.QuantumTravel;
        var p = s.Power;
        return new
        {
            s.Name, s.ClassName, maker = s.Manufacturer, type = Label(s.Type),
            health = s.HasHealth ? s.Health : (float?)null, lights = s.LightsEnabled,
            doors = s.Doors == null ? null : new { open = Label(s.Doors.OpenState), @lock = Label(s.Doors.LockState) },
            ann = a == null ? null : new
            {
                pwr = Label(a.Pwr), wpn = Label(a.Wpn), thr = Label(a.Thr), shld = Label(a.Shld),
                cool = Label(a.Cool), qdrv = Label(a.Qdrv), radr = Label(a.Radr), prox = Label(a.Prox),
                hit = Label(a.Hit), misl = estimate.Missile
            },
            power = p == null ? null : new
            {
                p.Powerplants, p.Engines, p.Weapons, p.Coolers, life_support = p.LifeSupport, gravity_generators = p.GravityGenerators,
                p.Sensors, shield_generators = p.ShieldGenerators, shield_emitters = p.ShieldEmitters
            },
            shields = s.Shields == null ? null : new { s.Shields.Level, s.Shields.Faces },
            mode = s.MasterMode == null ? null : Label(s.MasterMode.Mode), spooled = s.MasterMode?.Spooled,
            qt = q == null ? null : new
            {
                state = Label(q.State), spool = q.SpoolRatio, calib = q.CalibrationRatio, dest = q.Destination?.DisplayName,
                eta = q.HasEtaSeconds && float.IsFinite(q.EtaSeconds) ? q.EtaSeconds : (float?)null,
                dist = q.HasRemainingDistanceM && double.IsFinite(q.RemainingDistanceM) ? q.RemainingDistanceM : (double?)null
            },
            flight = s.Flight == null ? null : Flight(s.Flight, estimate)
        };
    }

    private static object Flight(VehicleFlight flight, FlightEstimator estimate)
    {
        var s = flight.Settings;
        var i = flight.Instruments ?? new VehicleFlightInstruments();
        var f = flight.State ?? new VehicleFlightState();
        var b = i.Boost;
        var readings = new Dictionary<string, object?>
        {
            ["landed"] = f.IsLanded, ["gear"] = Label(f.Gear), ["vtol"] = Label(f.Vtol), ["speed"] = estimate.Speed,
            ["altitude"] = estimate.Altitude, ["radarAlt"] = estimate.Radar, ["altEst"] = estimate.Height,
            ["vsi"] = i.VerticalSpeedIndicator, ["density"] = i.AtmosphericDensity, ["heading"] = i.Heading,
            ["h2"] = i.HydrogenFuel, ["qtFuel"] = i.HasQuantumFuel ? i.QuantumFuel : null,
            ["g"] = i.GMeter == null ? null : new { cur = i.GMeter.Current, i.GMeter.Max },
            ["boost"] = b == null ? null : new { b.Engaged, b.Output, b.Reserves, b.Critical },
            ["coupled"] = s?.IfcsCoupled?.Enabled, ["esp"] = s?.IfcsEsp?.Enabled, ["gsafe"] = s?.IfcsGSafe?.Enabled,
            ["cruise"] = s?.IfcsCruiseMode?.Enabled, ["limiter"] = s?.IfcsSpeedLimiter?.Enabled,
            ["prox"] = s?.IfcsProximityAssist?.Enabled, ["gcomp"] = s?.IfcsGravityCompensation?.Enabled,
            ["more"] = s == null ? null : new
            {
                proxLanding = s.IfcsProximityAssistLanding?.Enabled, stability = s.IfcsStability?.Enabled,
                core = s.IfcsCore?.Enabled, wind = s.IfcsWindCompensation?.Enabled, command = s.IfcsCommandBehaviour?.Enabled,
                brakeBoost = s.IfcsSpacebreakEnablesBoost, boostNoGsafe = s.IfcsGSafeDisabledByBoost,
                coursePred = s.CoursePrediction, lightAmp = s.FlightLightAmplification,
                advScm = s.AdvancedHudEnabledScm, advNav = s.AdvancedHudEnabledNav, advLabels = s.AdvancedHudLabels
            }
        };
        if (estimate.QuantumSpeedSource) readings["speedFrom"] = "qt";
        readings["radarCal"] = true;
        if (estimate.OnPad) readings["radarPad"] = true;
        if (estimate.Held) readings["radarHeld"] = true;
        return readings;
    }
}
