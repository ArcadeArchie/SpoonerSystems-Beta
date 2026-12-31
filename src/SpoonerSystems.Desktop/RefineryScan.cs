using SpoonerSystems.Desktop.Scanning;

namespace SpoonerSystems.Desktop;

internal sealed record TerminalOrder(RefineryStation Station, int Number, long Due, string Ores)
{
    internal bool Compatible(int number) => Number == 0 || number == 0 || Number == number;
}

internal sealed class RefineryScan
{
    private TerminalOrder[] previous = [];
    private long last;
    internal void Reset() => previous = [];

    internal TerminalOrder[] Read(RefineryReader.Look look, RefineryStation? nearby, string? system, long now)
    {
        var label = RefineryStation.FromLog(look.place, nearby?.SystemName ?? system);
        var station = RefineryStation.Known.Contains(label) ? label : nearby;
        if (station == null || nearby != null && nearby != station) { Reset(); return []; }

        var candidates = now - last is >= 0 and < 45 ? previous.ToList() : [];
        var current = new List<TerminalOrder>();
        var confirmed = new List<TerminalOrder>();
        last = now;
        // Match readable IDs first so an obscured number cannot take a
        // neighbouring card's confirmation when both timers are identical.
        foreach (var card in look.orders.OrderByDescending(c => c.no > 0))
        {
            if (ScanResults.Remaining(card.time) is not int seconds ||
                card.no > 0 && current.Any(x => x.Number == card.no)) continue;
            var order = new TerminalOrder(station, card.no, now+seconds, ScanResults.Refined(card.rows));
            current.Add(order);
            // Pair cards one-to-one across distinct frames. Two cards can have
            // the same time remaining even when one number was unreadable.
            var prior = candidates.Where(p => p.Station == station && order.Compatible(p.Number)
                && Math.Abs(p.Due-order.Due) < 96).OrderByDescending(p => p.Number == order.Number)
                .ThenBy(p => Math.Abs(p.Due-order.Due)).FirstOrDefault();
            if (prior == null) continue;
            candidates.Remove(prior);
            confirmed.Add(order with
            {
                Number = card.no > 0 ? card.no : prior.Number,
                Due = Math.Min(prior.Due, order.Due),
                Ores = prior.Ores == order.Ores ? order.Ores : ""
            });
        }
        previous = current.ToArray();
        return confirmed.ToArray();
    }
}

internal sealed partial record RefineryBook
{
    public TerminalOrder[] Dismissed { get; init; } = [];

    internal RefineryBook Import(TerminalOrder[] cards, long now)
    {
        List<RefineryOrder> result = [..Orders];
        var matched = new HashSet<Guid>();
        bool changed = false;
        foreach (var card in cards.OrderByDescending(c => c.Number > 0))
        {
            if (Dismissed.Any(x => x.Station == card.Station && card.Compatible(x.Number) &&
                Math.Abs(card.Due-x.Due) < 600)) continue;
            var same = Orders.Where(o => !o.FromLog && !matched.Contains(o.Id) && o.Station == card.Station
                && card.Compatible(o.Number)).ToArray();
            var job = same.Where(o => Math.Abs((o.TerminalDue ?? o.Due)-card.Due) < (o.Scanned && o.Number > 0 ? 600 : 96))
                .OrderByDescending(o => o.Number > 0 && o.Number == card.Number)
                .ThenBy(o => Math.Abs((o.TerminalDue ?? o.Due)-card.Due)).FirstOrDefault();
            job ??= same.FirstOrDefault(o => !o.Ready && o.Scanned && card.Number > 0 && o.Number == card.Number &&
                (o.ManualTimer || o.ManualOres || card.Ores.Length > 0 && card.Ores == o.Ores));
            if (job == null)
            {
                result.Add(new(Guid.NewGuid(), card.Station, card.Ores == "" ? "Ores unread" : card.Ores,
                    RefineryMethod.All[0].Name, "", now, card.Due, Number: card.Number, Scanned: true));
                changed = true;
                continue;
            }
            matched.Add(job.Id);
            if (job.Ready) continue;
            bool keepTimer = job.ManualTimer || !job.Scanned;
            long due = keepTimer ? job.Due : Math.Abs(card.Due-job.Due) < 96 ? Math.Min(job.Due,card.Due) : card.Due;
            if (Math.Abs(due-job.Due) <= 2) due = job.Due;
            var updated = job with
            {
                Number = card.Number > 0 ? card.Number : job.Number,
                Due = due, Scanned = true,
                ManualTimer = keepTimer,
                TerminalDue = keepTimer ? job.TerminalDue ?? card.Due : null,
                ManualOres = job.ManualOres || !job.Scanned,
                Ores = job.Scanned && !job.ManualOres && card.Ores != "" ? card.Ores : job.Ores
            };
            if (updated == job) continue;
            result[result.IndexOf(job)] = updated;
            changed = true;
        }
        return changed ? this with { Orders = result.ToArray() } : this;
    }
}
