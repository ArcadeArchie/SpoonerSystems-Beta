using Sc.Game.Telemetry.V1;

namespace SpoonerSystems.Server;

// Only the current stream can supply missing details. The on-disk history is
// for previously seen objectives, never a source of current mission state.
internal sealed class TrackedContract(LogData data)
{
    private uint revision;
    private ContractDetails? details;

    private sealed record Entry(string Title, List<string> Steps, long T);

    internal ContractDetails? Read(ActorContract? contract)
    {
        if (contract?.Details is not { } next || next.ContractId == "" && next.Title == "")
        {
            if (contract == null || contract.Revision == 0 || contract.Revision != revision) details = null;
            return details;
        }

        revision = contract.Revision;
        if (next.Equals(details)) return details;
        details = next;
        var seen = data.Read<Dictionary<string, Entry>>("contract-seen");
        var id = Limit(next.ContractId == "" ? next.Title : next.ContractId, 80);
        if (!seen.TryGetValue(id, out var entry) || entry?.Steps == null)
            entry = new(Limit(next.Title, 160), [], 0);
        var step = Limit(next.CurrentObjective?.Text ?? "", 240);
        if (step != "" && !entry.Steps.Contains(step)) entry.Steps.Add(step);
        seen[id] = entry with { Steps = entry.Steps.TakeLast(24).ToList(), T = DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
        data.Save("contract-seen", seen.Where(x => x.Value != null).OrderBy(x => x.Value.T).TakeLast(40)
            .ToDictionary(x => x.Key, x => x.Value));
        return details;
    }

    private static string Limit(string text, int length) => text[..Math.Min(length, text.Length)];
}
