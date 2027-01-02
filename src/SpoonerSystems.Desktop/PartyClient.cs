using System.Runtime.InteropServices;
using System.Text.Json;

namespace SpoonerSystems.Desktop;

internal sealed partial class SocialClient
{
    internal static readonly string[] Messages = ["Hey!","Thanks for joining!","Invite me in game!","No way!",
        "Join Discord","Good job!","I'm sad!","Help me!","Thumbs up","Laugh","Surprised","Fire","Heart"];
    internal JsonElement Roster { get; private set; }
    internal event Action<string, int, string>? Speech;
    internal bool Away { get; set; }
    internal bool Leader => IsLeader(Roster);
    internal bool Private => Roster.Field("private").ValueKind == JsonValueKind.True;
    internal bool CanInvite => !Private || Leader;
    private long nextMessage;

    internal async Task PartyCommand(string action, string? target = null, string? squad = null, int message = -1, bool on = false)
    {
        if (party == null) throw new InvalidOperationException("Join a party first.");
        if (action is "private" or "squad-new" || action == "squad-set" && (target != partyId || squad != null))
            if (!Leader) throw new InvalidOperationException("Only the party leader can do this.");
        if (target != null && !Roster.Rows("members").Any(p => p.Str("id") == target))
            throw new InvalidOperationException("This pilot left the party.");
        var data = new Dictionary<string, object?> { ["id"] = partyId, ["key"] = partyKey, ["act"] = action };
        switch (action)
        {
            case "private": data["on"] = on; break;
            case "squad-new": break;
            case "squad-set" when target != null && (squad == null || Roster.Rows("squads").Any(s => s.ToString() == squad)):
                data["target"] = target; data["squad"] = squad; break;
            case "say" when message >= 0 && message < Messages.Length:
                if (Environment.TickCount64 < nextMessage) throw new InvalidOperationException("Wait two seconds between messages.");
                nextMessage = Environment.TickCount64 + 2000;
                data["k"] = message; data["to"] = target; break;
            default: throw new InvalidOperationException("Check the party selection.");
        }
        await Post($"party/{PartyCode}/act", data, party.Token);
    }

    internal async Task<string[]> OrgFriends()
    {
        var recipients = new List<string>();
        foreach (var fids in profile.Friends.Keys.ToArray().Chunk(100))
        {
            var who = (await Call("org/who", new { fids })).Field("who");
            recipients.AddRange(fids.Where(fid => who.Field(fid).Str("rel") == "same"));
        }
        return recipients.ToArray();
    }

    internal async Task OperationParty(string id, string op, bool join)
    {
        if (id == "" || op == "") throw new InvalidOperationException("Missing operation.");
        if (join)
        {
            if (PartyCode != null) throw new InvalidOperationException("Leave the current party first.");
            var response = await Call("org/opjoin", new { id, op });
            await Party(response.Str("code"));
            return;
        }
        if (PartyCode == null) await Party(null);
        if (!CanInvite) throw new InvalidOperationException("Only the leader can invite pilots to a private party.");
        await Call("org/opparty", new { id, op, code = PartyCode });
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInput { public uint Size, Time; }
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LastInput input);

    internal static bool Idle()
    {
        if (!OperatingSystem.IsWindows()) return false;
        LastInput input = new() { Size = (uint)Marshal.SizeOf<LastInput>() };
        return GetLastInputInfo(ref input) && unchecked((uint)Environment.TickCount - input.Time) >= 300000;
    }

    internal static object State(Snapshot snapshot, bool sharing, bool away)
    {
        if (!sharing || snapshot.Live is not { } live) return away ? new { idle = true } : new { };
        var vehicle = live.Vehicle;
        double? Percent(double? value) => value is double n ? Math.Round(Math.Clamp(n <= 1.0001 ? n * 100 : n, 0, 100)) : null;
        return new
        {
            idle = away,
            ship = vehicle?.Name,
            model = vehicle?.ClassName?.ToLowerInvariant(),
            maker = vehicle?.Maker,
            loc = live.Actor?.Location,
            shard = live.Game?.Shard,
            sys = StarAtlas.Locate(snapshot, DateTimeOffset.UtcNow.ToUnixTimeSeconds())?.SystemId,
            foot = vehicle == null,
            role = live.Actor?.Role,
            aboard = snapshot.Aboard is { Owner: { Length: > 0 } } a ? new { owner = a.Owner, ship = a.Ship, model = vehicle?.ClassName?.ToLowerInvariant() } : null,
            hull = Percent(vehicle?.Health),
            faces = vehicle?.Shields?.Faces?.Select(f => Percent(f)).ToArray(),
            shield = Percent(vehicle?.Shields?.Level),
            mode = vehicle?.Mode,
            speed = vehicle?.Flight?.Speed is double speed ? (double?)Math.Round(speed) : null
        };
    }
}
