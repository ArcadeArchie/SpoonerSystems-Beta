using System.Drawing;
using Avalonia.Headless;
using SpoonerSystems.Desktop.Scanning;

namespace SpoonerSystems.Desktop.Tests;

public partial class DesktopTests
{
    [Fact]
    public void Scanner_training_survives_restart_and_can_be_reset_without_enabling_prompts()
    {
        var dir = Directory.CreateTempSubdirectory("ScannerLessons-");
        try
        {
            string path=Path.Combine(dir.FullName,"scanner-learned.txt");
            var lesson=new MiningScanner.Lesson { value=3170, tall=1080, ph=30 };
            foreach (var digit in new[]{3,10,1,7,0})
                lesson.pieces.Add(new() { d=digit, wide=3, a=new float[3*24] });
            File.WriteAllLines(path,["damaged",lesson.Line()]);
            MiningScanner Open()
            {
                var reader=new MiningScanner(_=>{});
                reader.LoadLessons(path);
                return reader;
            }
            var initial=Open();
            Assert.Equal(1,initial.LessonCount);
            Assert.Equal("0137",initial.DigitsKnown);
            initial.SetAsks(false);
            var next=Open();
            Assert.False(next.Asks);
            Assert.Equal("0137",next.DigitsKnown);
            next.ForgetLessons();
            Assert.Equal(0,Open().LessonCount);
            Assert.False(Open().Asks);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task Scan_dashboard_only_applies_current_results_and_keeps_manual_edits_and_deleted_orders()
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(DesktopTests));
        var temp = Directory.CreateTempSubdirectory("SpoonerScan-");
        try
        {
            await session.Dispatch(async () =>
            {
                var path = Path.Combine(temp.FullName, "desktop.json");
                var window = new MainWindow(path);
                var mining = window.Mining;
                var refinery = mining.Refinery;
                MiningScanner? active = null;
                mining.StartReader = reader => active = reader;
                window.Show();
                try
                {
                    window.MiningPage.IsSelected = true;
                    Assert.Null(active);
                    mining.AutoRead.IsChecked = true;
                    var scanner = Assert.IsType<MiningScanner>(active);
                    Assert.True(scanner.Wanted);
                    scanner.Found(3170,Rectangle.Empty);
                    mining.Break.Mass.Text = "300";
                    scanner.RockFound(new() { mass=5049,res=27,inst=1.5,side=-1 });
                    scanner.ListsFound(new() { cap="32.00", used="1.61", cargo="IRONORE,521,1.61" },0);
                    await Until(() => mining.Break.Mass.Text == "5049" && mining.Rock.Hold.Children.Count == 1);
                    Assert.Equal("3170",mining.Rs.Text);
                    Assert.True(mining.Break.Adjusted.IsChecked);
                    Assert.Equal("27",mining.Break.Resistance.Text);
                    List<Placard> Cards() => window.overlay.Compose(GameArea,Environment.TickCount64+200);
                    Assert.Contains("BREAK",Assert.Single(Cards()).Card.Label);
                    scanner.RockFound(new() { mass=5049, res=27, extract=true });
                    await Until(() => mining.Break.Mass.Text == "300");
                    Assert.Empty(Cards());
                    scanner.RockFound(new() { mass=5049, res=27 });
                    await Until(() => mining.Break.Mass.Text == "5049");
                    mining.Break.Mass.Text = "4500";
                    scanner.RockGone();
                    scanner.Found(4000,Rectangle.Empty);
                    window.FlightPage.IsSelected = true;
                    Assert.False(scanner.Enabled);
                    Assert.Empty(Cards());
                    window.ShowSnapshot(new(Live: new(new(null, ["Nyx","Levski"],null,null,"on_foot"),null,null)));
                    Assert.NotSame(scanner,active);
                    Assert.True(active!.RefWanted);
                    Assert.False(active.Wanted);
                    var look = new RefineryReader.Look { place="Levski", orders=[
                        new() { no=3, rows="IRON,521,50,45,5", time="1h 30m" }] };
                    active.RefFound(look);
                    active.RefFound(look);
                    await Until(() => refinery.Orders.ItemCount == 1);
                    Assert.Equal("3170",mining.Rs.Text);
                    Assert.Equal("4500",mining.Break.Mass.Text);
                    window.MiningPage.IsSelected = true;
                    Click(mining.RefineTab);
                    refinery.Orders.SelectedIndex = 0;
                    var order = Assert.IsType<RefineryOrder>(refinery.Orders.SelectedItem);
                    Assert.Equal(3,order.Number);
                    Assert.Contains("Iron", order.Ores);
                    refinery.Note.Text = "Personal pickup";
                    refinery.Minutes.Text = "14";
                    Click(refinery.Save);
                    var manual = Assert.IsType<RefineryOrder>(refinery.Orders.SelectedItem);
                    Assert.NotEqual(order.Due,manual.Due);
                    refinery.Import([new(order.Station,3,order.Due,order.Ores)]);
                    Assert.Equal(manual, Assert.Single(refinery.Orders.Items.OfType<RefineryOrder>()));
                    window.Width = window.MinWidth;
                    window.Height = window.MinHeight;
                    Render(window,"refinery-auto");
                    Click(refinery.Remove);
                    mining.AutoRead.IsChecked = false;
                    Assert.False(active.Enabled);
                    var saved = window.ReadDesk<RefineryBook>("refinery");
                    Assert.Empty(saved.Orders);
                    Assert.Empty(saved.Import([new(order.Station,3,order.Due,order.Ores)],order.Created).Orders);
                }
                finally { window.Close(); }
                return true;
            }, CancellationToken.None);
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public void Scan_scope_tracks_pilot_activity_location_and_active_tab()
    {
        Snapshot Frame(string activity, string station) =>
            new(Live: new(new(null, ["Stanton", station,"Lobby"], null,null,activity),null,null));
        Assert.Null(ScanScope.For(new(), false,false));
        Assert.Null(ScanScope.For(new(), true,true));
        Assert.True(ScanScope.For(new(), true,false)!.Rocks);
        Assert.Null(ScanScope.For(Frame("eva","Levski"),true,false));
        Assert.Null(ScanScope.For(Frame("seated","ARC-L1"),false,false));
        var active = ScanScope.For(Frame("seated","ARC-L1"),true,false)!;
        Assert.True(active.Rocks);
        Assert.False(active.Refinery);
        Assert.Null(ScanScope.For(Frame("on_foot","Lorville"),false,false));
        var terminal = ScanScope.For(Frame("on_foot","ARC-L1"),false,false)!;
        Assert.Equal("ARC-L1 Wide Forest Station", terminal.Station!.Name);
        Assert.True(terminal.Refinery);
        Assert.False(terminal.Rocks);
    }

    [Fact]
    public void Scan_confirmations_and_inventory_use_the_bundled_hud_formats()
    {
        var reader = new MiningScanner(_ => { });
        reader.SetKnown(string.Join(",", MiningCatalog.Ores.Select(o => $"{o.Rs}x12")));
        Assert.True(reader.KnownCount > 20);
        var hit = new MiningScanner.Hit { value = 3170 };
        Assert.False(reader.Sure(hit, 1));
        Assert.True(reader.Sure(hit, 2));
        hit.loose = true;
        Assert.False(reader.Sure(hit, 2));
        Assert.True(reader.Sure(hit, 3));
        var votes = new ListVotes();
        var rows = new RockReader.Lists { scu = "13.44", comp = "14.34,TORITEORE,528|76.17,TORITEORE,262|9.47,INERTMATERIALS,0",
            used = "10.31", cap = "32.00", cargo = "IRONORE,325,6.69|IRONORE,521,1.61|TORITEORE,262,0.92|INERTMATERIALS,0,0.87|TORITEORE,528,0.20" };
        Assert.False(votes.Add(rows,true));
        Assert.True(votes.Add(rows,true));
        var result = ScanResults.Inventory(new(), votes.Best(true),5049);
        Assert.Equal(100, result.Assigned, 4);
        Assert.Equal(13.44,result.Volume);
        Assert.Equal(10.31,result.Used,4);
        Assert.Equal(521,result.Hold[1].Quality);
        Assert.Equal(Portion.Inert,result.Composition[2].Name);
        Assert.Same(result, ScanResults.Inventory(result,rows,5049));
        rows.comp = "50,IRON,521";
        rows.cargo = "IRON,521,?";
        Assert.Same(result,ScanResults.Inventory(result,rows,5049));
        Assert.Equal([], ScanResults.Inventory(result,new() { used = "0.00", cap = "32.00" },0).Hold);
    }

    [Theory]
    [InlineData("1d 2h 03m 14s",93794)]
    [InlineData("2H 5rn",7560)]
    [InlineData("Ih 3Om",5460)]
    [InlineData("25s",25)]
    [InlineData("2d 24h",null)]
    [InlineData("5m 71s",null)]
    [InlineData("20d",null)]
    [InlineData("Processing",null)]
    public void Scan_times_recover_ocr_substitutions_and_reject_invalid_timers(string time, int? seconds)
        => Assert.Equal(seconds,ScanResults.Remaining(time));

    [Fact]
    public void Scan_refinery_pairs_frames_distinguishes_simultaneous_orders_and_reconciles_completion()
    {
        var scan = new RefineryScan();
        var look = new RefineryReader.Look { place = "ARC-L1", orders = [
            new() { no=1, time="2h 5m", rows="IRON,521,50,45,5" },
            new() { no=2, time="2h 5m", rows="TORITE,528,70,65,5" }] };
        Assert.Empty(scan.Read(look,null,null,100));
        Assert.Empty(scan.Read(look,null,null,150));
        var orders = scan.Read(look,null,null,152);
        Assert.Equal(2,orders.Length);
        Assert.Contains("Iron   ·   Q521 × 50",orders[0].Ores);
        var book = new RefineryBook { Since=0 }.Import(orders,152);
        Assert.Equal(2,book.Orders.Length);
        Assert.Same(book,book.Import(scan.Read(look,null,null,155),155));
        look.orders.Reverse();
        look.orders[0].no = 0;
        var partial = scan.Read(look,null,null,157);
        Assert.Equal(2,partial.Length);
        Assert.Same(book,book.Import(partial,157));
        var ready = book.Advance(orders[0].Due,[new(orders[0].Due,"ARC-L1",2)],"Stanton");
        Assert.All(ready.Orders,o=>Assert.True(o.Ready));
        Assert.Equal(2,ready.Orders.Length);
        Assert.Empty(scan.Read(look,RefineryStation.Known.Last(),null,158));
    }

    [Fact]
    public void Scan_matched_to_a_manual_order_keeps_its_timer_and_contents()
    {
        var station = RefineryStation.Known[0];
        var manual = new RefineryOrder(Guid.NewGuid(),station,"My iron","XCR Reaction","Pickup",100,5000);
        var book = new RefineryBook { Orders = [manual] };
        var card = new TerminalOrder(station,4,4950,"Iron");
        var imported = book.Import([card],200);
        var order = Assert.Single(imported.Orders);
        Assert.Equal(manual with { Number=4, Scanned=true, ManualTimer=true, ManualOres=true, TerminalDue=4950 },order);
        Assert.Same(imported,imported.Import([card],201));
    }

    [Fact]
    public void Scan_windows_ocr_finds_the_refinement_center_on_an_in_memory_fixture()
    {
        var reader = new MiningScanner(_ => { });
        if (!reader.Ready()) return; // Windows OCR language packs are optional.
        using var bitmap = new Bitmap(1920,1080);
        using var g = Graphics.FromImage(bitmap);
        using var font = new Font("Arial", 38, FontStyle.Bold, GraphicsUnit.Pixel);
        using var small = new Font("Arial", 22, FontStyle.Bold, GraphicsUnit.Pixel);
        g.Clear(Color.Black);
        g.DrawString("REFINEMENT CENTER",font,Brushes.White,738,110);
        g.DrawString("PROCESSING",small,Brushes.White,656,260);
        g.DrawString("IRON",small,Brushes.White,656,372);
        g.DrawString("521",small,Brushes.White,865,372);
        g.DrawString("TIME REMAINING",small,Brushes.White,650,860);
        g.DrawString("2h 15m",small,Brushes.White,947,860);
        Assert.True(reader.RefineryOpen(bitmap));
        var read = reader.ReadRefinery(bitmap);
        Assert.NotNull(read);
        var order = Assert.Single(read.orders);
        Assert.True(ScanResults.Remaining(order.time)==8160, order.time);
        Assert.Contains("IRON",order.rows);
    }

    [Fact]
    public void Scan_windows_ocr_accepts_a_pinned_signature_but_rejects_plain_numbers()
    {
        var reader = new MiningScanner(_ => { });
        if (!reader.Ready()) return;
        using var bitmap = new Bitmap(500,180);
        using var g = Graphics.FromImage(bitmap);
        using var font = new Font("Arial", 38, FontStyle.Bold, GraphicsUnit.Pixel);
        g.Clear(Color.Black);
        g.DrawString("3,170", font, Brushes.White, 150, 70);
        Assert.Null(reader.Read(bitmap,Point.Empty,1.3f));
        g.FillEllipse(Brushes.Orange,119,76,23,26);
        Assert.Equal(3170,reader.Read(bitmap,Point.Empty,1.3f)?.value);
    }
}
