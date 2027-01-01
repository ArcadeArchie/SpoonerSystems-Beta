using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace SpoonerSystems.Desktop;

internal sealed partial class DesktopSettings
{
    private readonly TextBlock release = Label(Appearance.Translate("Waiting for the local server")), pending = Label(""), gameCrash = Label(""),
        reportState = Label(""), changeLog = Label(""), attachments = Label("");
    private readonly TextBox note = new() { PlaceholderText = Appearance.Translate("What happened?"), AcceptsReturn = true, MaxLength = 2000, Height = 75 };
    private readonly ProgressBar progress = new() { Height = 5, IsVisible = false };
    private readonly StackPanel review = Stack();
    private readonly StackPanel betaActions = Stack();
    private readonly NumericUpDown speed = new() { Minimum = 0, Maximum = 10000, Width = 140 };
    private Button install = null!, pause = null!, stable = null!, dismiss = null!, sendGame = null!;
    private double pollRelease;
    private bool checking, sending, downloadPaused;
    private string[] pictures = [];

    private Control SupportPanel()
    {
        install = Command("Install assets",() => Release("install"),true);
        pause = Command("Pause",() => Release(!downloadPaused ? "pause?on=1" : "pause?on=0"));
        stable = Command("Return to stable",() => Release("stable"));
        install.IsVisible = pause.IsVisible = stable.IsVisible = false;
        dismiss = Command("Dismiss",() => Run(pending,async () => { await Request("report/dismiss",new {}); CheckPending(); }));
        sendGame = Command("Review game report",() => ReviewReport("game"));
        sendGame.IsVisible = dismiss.IsVisible = false;
        return Stack(Card("Signed asset updates",release,progress,changeLog,
            Row(Command("Check now",() => Release("check")),install,pause,stable,Command("Check beta access",CheckBeta)),betaActions,
            Row(Label(Appearance.Translate("Download limit · Mbps, 0 for unlimited")),speed,Command("Apply",() => Run(release,async () =>
            { await Request("desktop/preferences",new {downloadMbps=speed.Value??0}); release.Text = Appearance.Translate("Download limit saved."); }))),
            Label(Appearance.Translate("Asset changes apply on next launch. Use Update-Spooner.ps1 with a verified release ZIP or the private checkout for desktop updates."))),
            Card("Diagnostics",Row(pending,dismiss),gameCrash,
                Row(Command("Save ZIP locally",ExportReport),Command("Refresh",RefreshSupport)),
                Label(Appearance.Translate("The local ZIP includes raw logs and settings. Review it before sharing.")),note,
                Row(Command("Attach JPEGs",PickPictures),Command("Clear pictures",() => {pictures=[];attachments.Text="";}),attachments),
                Row(Command("Review app report",() => ReviewReport(dismiss.IsVisible ? "crash" : "manual")),
                    Command("Review mining report",() => ReviewReport("mining")),sendGame),review,reportState));
    }

    private void CheckPending() => Run(pending,async () =>
    {
        var p = (await Request("report/pending")).Field("pending");
        dismiss.IsVisible = p.ValueKind == JsonValueKind.Object;
        pending.Text = dismiss.IsVisible ? $"{p.Str("when")} · {p.Str("summary")}" : Appearance.Translate("No pending app crash.");
        if (dismiss.IsVisible && selected != "Support") main.Feedback("Crash report available in Systems → Support.");
    });

    private void RefreshSupport()
    {
        Release();
        CheckPending();
        Run(gameCrash,async () =>
        {
            var c = (await Request("report/gamecrash")).Field("crash");
            sendGame.IsVisible = c.ValueKind == JsonValueKind.Object;
            gameCrash.Text = !sendGame.IsVisible ? Appearance.Translate("No local game crash found.") :
                $"{Appearance.Translate("Game crash")} · {c.Str("when")}   {c.Str("build")} {c.Str("version")}   {c.Str("owner")}"+
                (c.Field("sent").ValueKind == JsonValueKind.True ? Appearance.Translate("   ·   sent") : "");
            var config = await Request("config");
            speed.Value = (decimal)Math.Clamp(config.Field("downloadMbps").Num(),0,10000);
        });
    }

    internal void ExportReport()
    {
        Select("Support");
        reportState.Text = Appearance.Translate("Building ZIP…");
        Run(reportState,async () =>
        {
            var response = await Request("report?quiet=1",new {});
            reportState.Text = response.Str("path") is {Length:>0} path ? Appearance.Translate("Saved · ")+path : response.Str("error");
        });
    }

    private void PickPictures() => Run(reportState,async () =>
    {
        var files = await main.StorageProvider.OpenFilePickerAsync(new() { AllowMultiple = true, Title = Appearance.Translate("Up to 3 JPEGs · 1 MB each"),
            FileTypeFilter = [new FilePickerFileType("JPEG") { Patterns = ["*.jpg","*.jpeg"] }] });
        if (files.Count == 0) return;
        List<string> accepted = [];
        foreach (var file in files.Take(3))
        {
            using var source = await file.OpenReadAsync();
            if (source.Length is < 4 or > 1_000_000) continue;
            var bytes = new byte[source.Length];
            await source.ReadExactlyAsync(bytes,main.Stop);
            if (bytes is [255,216,255,..]) accepted.Add(Convert.ToBase64String(bytes));
        }
        pictures = accepted.ToArray();
        attachments.Text = $"{pictures.Length} {Appearance.Translate("of")} {files.Count} {Appearance.Translate("attached")}";
    });

    private void ReviewReport(string kind)
    {
        if (sending) return;
        var copy = pictures;
        var comment = note.Text ?? "";
        var destination = Environment.GetEnvironmentVariable("SPOONER_RELAY") ?? "https://party.citizenspooner.com";
        review.Children.Clear();
        var summary = Label(string.Format(Appearance.Translate("Send {0} diagnostics to {1}?"), Appearance.Translate(kind), destination) + " " +
            string.Format(Appearance.Translate("Includes your handle, diagnostic excerpts, memory information, the note below and {0} picture(s)."), copy.Length) +
            Appearance.Translate(" Includes graphics adapter and driver details, crash event IDs and names and memory usage of the largest processes.") +
            (kind == "game" ? Appearance.Translate(" Includes game, GPU and anti-cheat crash logs.") : "")+"\n"+comment);
        review.Children.Add(summary);
        review.Children.Add(Row(Command("Send report",() => Run(reportState,async () =>
        {
            if (sending) return;
            sending = true;
            review.Children.Clear();
            reportState.Text = Appearance.Translate("Sending…");
            try
            {
                var response = await Request(kind=="game" ? "report/sendgame" : "report/send",new {kind,note=comment,pics=copy,hardware=true});
                if (response.Field("ok").ValueKind == JsonValueKind.True)
                {
                    reportState.Text = Appearance.Translate("Sent · issue ")+response.Str("issue");
                    if (note.Text == comment) note.Text = "";
                    if (pictures == copy) { pictures=[];attachments.Text=""; }
                    RefreshSupport();
                }
                else reportState.Text = response.Str("error");
            }
            finally { sending = false; }
        }),true),Command("Cancel",review.Children.Clear)));
    }

    private void CheckBeta() => Run(release,async () =>
    {
        var data = await Request("update/beta-guest",new {});
        if (data.Field("on").ValueKind != JsonValueKind.True)
        { release.Text = data.Str("error") is {Length:>0} error ? error : Appearance.Translate("No guest beta available."); return; }
        release.Text = Appearance.Translate("Guest beta available · ")+data.Str("latest");
        betaActions.Children.Clear();
        betaActions.Children.Add(Command("Download guest beta",() => Run(release,async () =>
        {
            betaActions.Children.Clear();
            var beta = await Request("update/beta-guest?get=1",new {});
            Release("beta",beta);
        })));
    });

    private void SupportTick(double now)
    {
        if (pollRelease > 0 && now >= pollRelease && main.SystemsPage.IsSelected && selected == "Support") Release();
    }

    private void Release(string? action=null,object? body=null)
    {
        if (checking) return;
        checking = true;
        pollRelease = 0;
        if (action == "check") release.Text = Appearance.Translate("Checking for signed updates…");
        Run(release,async () =>
        {
            try
            {
                var data = action == null ? await Request("update") : await Request("update/"+action,body ?? new {});
                var state = data.Str("status");
                bool busy = state is "checking" or "downloading" or "unpacking";
                if (busy) pollRelease = Environment.TickCount64/1000d + 1;
                pause.IsVisible = state == "downloading";
                downloadPaused = data.Field("paused").ValueKind == JsonValueKind.True;
                pause.Content = Appearance.Translate(downloadPaused ? "Resume" : "Pause");
                stable.IsVisible = state == "idle" && data.Field("beta").ValueKind == JsonValueKind.True;
                install.IsVisible = state == "idle" && data.Field("newer").ValueKind == JsonValueKind.True && data.Field("refused").ValueKind != JsonValueKind.True;
                var size = data.Field("size").Num();
                progress.IsVisible = busy;
                progress.IsIndeterminate = size <= 0 || !pause.IsVisible;
                progress.Value = size > 0 ? Math.Clamp(data.Field("got").Num()*100/size,0,100) : 0;
                release.Text = $"{Appearance.Translate("Installed")} · {data.Str("current")}    {Appearance.Translate("Latest")} · {data.Str("latest")}    "+
                    (state == "ready" ? Appearance.Translate("Ready · restart the app") : pause.IsVisible ? $"{(downloadPaused ? Appearance.Translate("Paused") : Appearance.Translate("Downloading"))} · {data.Str("mb")} MB" : state) +
                    (data.Field("refusedAsk").ValueKind == JsonValueKind.True ? Appearance.Translate(" · Invalid beta offer") : " "+data.Str("error"));
                changeLog.Text = data.Str("notes");
            }
            finally { checking = false; }
        });
    }
}
