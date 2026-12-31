using Grpc.Core;
using Sc.Game.Telemetry.V1;

namespace SpoonerSystems.Acceptance;

internal sealed class FakeGame(string root) : GameTelemetryService.GameTelemetryServiceBase
{
    private bool Flag(string file) => File.Exists(Path.Combine(root,file));

    private void Authorize(ServerCallContext context)
    {
        if (Flag("require-auth") && context.RequestHeaders.GetValue("authorization") != "Bearer sample-test-token")
            throw new RpcException(new Status(StatusCode.Unauthenticated,"Test game requires authorization"));
    }

    public override Task<ListTriggerableActionsResponse> ListTriggerableActions(
        ListTriggerableActionsRequest request, ServerCallContext context)
    {
        Authorize(context);
        return Task.FromResult(new ListTriggerableActionsResponse
        {
            Actions = {
                new TriggerableAction { ActionName="v_lights", Category="ship", Holdable=true },
                new TriggerableAction { ActionName="v_power_toggle" },
                new TriggerableAction { ActionName="v_self_destruct" }
            }
        });
    }

    public override Task<TriggerGameActionResponse> TriggerGameAction(TriggerGameActionRequest request, ServerCallContext context)
    {
        Authorize(context);
        return Task.FromResult(new TriggerGameActionResponse {
            Status = TriggerGameActionStatus.Ok, Message = $"{request.ActionName}/{request.HoldMs}"
        });
    }

    public override async Task TelemetryStream(TelemetryStreamRequest request,
        IServerStreamWriter<TelemetryStreamResponse> output, ServerCallContext context)
    {
        Authorize(context);
        var frame = new TelemetryStreamResponse
        {
            Header = new(),
            Actor = new()
            {
                State = new()
                {
                    PlayerName = "Test Pilot", Locomotion = ActorLocomotionState.Seated, UecBalance = 1234567,
                    Location = new() { Hierarchy = { new LocationName { Id="moon", DisplayName="Daymar" } } }
                },
                Vitals = new() { Health = new() { Current=75, Max=100 } }
            },
            Vehicle = new() { State = new() { Name="Test Ship", ClassName="TEST_Ship", Health=.875f } },
            Game = new() { State=GameState.InGame, Debug = new() { Fps=62.5f, ShardName="Local-001" } },
            Weapons = new() { PresetName="Group A" }
        };
        while (!context.CancellationToken.IsCancellationRequested)
        {
            if (Flag("track"))
            {
                var actor = frame.Actor.State;
                var contract = actor.TrackedContract ??= new();
                contract.Revision = Flag("new-revision") ? 8u : 7u;
                if (Flag("revision-only"))
                {
                    contract.Details = null;
                    actor.PlayerName = "Sparse frame";
                }
                else contract.Details = new() { ContractId="fixture", Title="Courier",
                    CurrentObjective = new() { Text = Flag("deliver") ? "Deliver" : "Collect" } };
            }
            if (Flag("flight")) Flight(frame);
            frame.Header.Sequence++;
            await output.WriteAsync(frame);
            await Task.Delay(100, context.CancellationToken);
        }
    }

    private void Flight(TelemetryStreamResponse frame)
    {
        var state = frame.Vehicle.State;
        var flight = state.Flight ??= new() { State = new(), Instruments = new() };
        bool landed = flight.State.IsLanded = !Flag("takeoff");
        var readings = flight.Instruments;
        readings.Altitude = landed ? 100 : 145;
        readings.RadarAltitude = Flag("radar") ? 25 : landed ? 5 : 145;
        if (Flag("lost"))
        {
            readings.Altitude = readings.RadarAltitude = 3.4e38f;
            readings.VerticalSpeedIndicator = 10;
        }
        readings.Heading = 90;
        readings.Speed = 42;
        if (Flag("parked"))
        {
            readings.Speed = readings.Altitude = 0;
            if (!landed)
            {
                readings.RadarAltitude = Flag("return") ? 1 : (float)(90 + frame.Header.Sequence * .6);
                readings.VerticalSpeedIndicator = 6;
            }
        }
        if (Flag("jump"))
        {
            state.QuantumTravel = new()
            {
                State = Flag("arrive") ? QuantumTravelState.Idle : QuantumTravelState.Traveling,
                Destination = new() { DisplayName="Daymar" },
                RemainingDistanceM = 10000000d - frame.Header.Sequence * 1000
            };
            state.Annunciators = new() { Misl = VehicleAnnunciator.Types.AnnunciatorState.MajorFlashing };
        }
        if (Flag("new-ship")) state.ClassName = "TEST_Other";
    }
}
