using System.Text.Json;
using Avalonia.Controls;

namespace SpoonerSystems.Desktop;

public sealed partial class NavigationView
{
    internal sealed record DangerReport(Site A, Site? B, string Kind, double Until,string Id="")
    {
        internal bool Near(Site? site,double now) => site != null &&
            (A.Id==site.Id || A.DistanceTo(site,now)<=30 || B?.Id==site.Id || B?.DistanceTo(site,now)<=30);
    }

    internal static IEnumerable<DangerReport> ForShard(JsonElement data,string? current,double now)
    {
        if (string.IsNullOrWhiteSpace(current)) yield break;
        var shardId=Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(current)))[..10];
        foreach (var item in data.Rows("list"))
        {
            if (item.Str("s")!=shardId || item.Field("q").ValueKind==JsonValueKind.True ||
                !StarAtlas.Index.TryGetValue(item.Str("a"),out var a)) continue;
            var other=item.Str("b");
            if (!StarAtlas.Index.TryGetValue(other,out var b) && other!="") continue;
            var kind=item.Str("what");
            if(!Kinds.Contains(kind) && kind!="trap") continue;
            var left=item.Field("left").ValueKind==JsonValueKind.Number ? item.Field("left").Num() :
                (kind=="trap" ? 600 : 3600)-Math.Max(0,item.Field("ago").Num());
            if(left>0) yield return new(a,b,kind,now+left,item.Field("id").ToString());
        }
    }
    private static readonly string[] Kinds = ["net","pirates","pvp","camp","other"];
    private readonly List<DangerReport> reports = [];
    private string? shard, warned;
    private double nextCheck, lastDeath, nextSun;
    private bool loadingReports;
    private Site? lastPosition;
    private double lastPositionAt;
    private SavedPoint? death;

    private DangerReport? prompt;
    private readonly Dictionary<string,double> asked = [];
    private void Ask(DangerReport? report)
    {
        prompt=report;
        DangerPrompt.IsVisible=report!=null;
        if(report==null) return;
        asked[report.Id]=Now+7200;
        DangerQuestion.Text=$"{report.Kind} · {report.A.Name} · "+Appearance.Translate("Is the reported danger still here?");
    }

    private async void Answer(bool present)
    {
        if(prompt is not { } report) return;
        Ask(null);
        if(report.Until<=Now || !reports.Contains(report)) return;
        try
        {
            var result=await owner.Preferences.relay.AnswerDanger(report.Id,present);
            if(result.Field("gone").ValueKind==JsonValueKind.True)
            {
                reports.Remove(report);
                ShowReports();
            }
            Status.Text=Appearance.Translate("Danger feedback sent.");
        }
        catch(Exception ex) when(NetworkError(ex)) { Status.Text=ex.Message; asked.Remove(report.Id); }
    }

    private void AttachReports()
    {
        DangerKind.ItemTemplate = Appearance.LocalizedChoice;
        DangerKind.ItemsSource = new[] { "Interdiction","Pirates","PvP fight","Camping","Other danger" };
        DangerKind.SelectedIndex = 0;
        GetDanger.Click += (_,_) => Fetch();
        PostDanger.Click += (_,_) => Fetch(true);
        MonitorDanger.IsCheckedChanged += (_,_) => { if (MonitorDanger.IsChecked==true) Fetch(); };
        StillThere.Click+=(_,_)=>Answer(true);
        Gone.Click+=(_,_)=>Answer(false);
        SkipDanger.Click+=(_,_)=>Ask(null);
        SendPartyPoint.Click+=async (_,_)=>{
            if(partyRecipients.Length==0 || MakeCode() is not string code) return;
            SendPartyPoint.IsEnabled=false;
            try
            {
                var response=await owner.Preferences.relay.Call("friends/marker",new {to=partyRecipients,code});
                MarkStatus.Text=Appearance.Translate("Party marker")+" · "+response.Field("sent").Num()+" sent · "+response.Field("waiting").Num()+" queued";
            }
            catch(Exception e) when(NetworkError(e)) { MarkStatus.Text=e.Message; }
            finally { SendPartyPoint.IsEnabled=partyRecipients.Length>0; }
        };
        EncodePoint.Click += (_,_) => MakeCode();
        ListOrgs.Click += async (_,_) =>
        {
            ListOrgs.IsEnabled = false;
            OrgRecipient.IsVisible = OrgWarning.IsVisible = SendOrgPoint.IsVisible = false;
            try
            {
                var response = await owner.Preferences.relay.Call("org/me",new {});
                var orgs = response.Rows("orgs").Where(o => o.Str("id") != "")
                    .Select(o => new DesktopSettings.Contact(o.Str("id"),o.Str("name"))).ToArray();
                OrgRecipient.ItemsSource = orgs;
                OrgRecipient.SelectedIndex = -1;
                OrgRecipient.IsVisible = OrgWarning.IsVisible = SendOrgPoint.IsVisible = orgs.Length > 0;
                MarkStatus.Text = orgs.Length > 0 ? Appearance.Translate("Choose an organization to share with.") : Appearance.Translate("No memberships found.");
            }
            catch(Exception e) when(NetworkError(e)) { MarkStatus.Text=e.Message; }
            finally { ListOrgs.IsEnabled = true; }
        };
        SendOrgPoint.Click += async (_,_) =>
        {
            if (OrgRecipient.SelectedItem is not DesktopSettings.Contact org || selected == null)
            { MarkStatus.Text = Appearance.Translate("Select a point and organization first."); return; }
            if (MakeCode() is not string code) return;
            SendOrgPoint.IsEnabled = false;
            try
            {
                var result = await owner.Preferences.relay.Call("org/marker",new
                {
                    id = org.Id, code, name = string.Concat((MarkerName.Text ?? selected.Name).EnumerateRunes().Take(40)),
                    place = string.Concat(selected.Context.EnumerateRunes().Take(80))
                });
                MarkStatus.Text = (result.Field("again").ValueKind == JsonValueKind.True ? Appearance.Translate("Already shared with ") : Appearance.Translate("Shared with ")) + org.Name;
            }
            catch(Exception e) when(NetworkError(e)) { MarkStatus.Text=e.Message; }
            finally { SendOrgPoint.IsEnabled = true; }
        };
        DecodePoint.Click += async (_,_) =>
        {
            var code=ShareCode.Text?.Trim()??"";
            if(code.Length==11 && code.StartsWith("SPOON-",StringComparison.Ordinal))
            {
                try { code=(await owner.Preferences.relay.ResolveMarker(code)).Str("code"); }
                catch(Exception e) when (NetworkError(e)) { MarkStatus.Text=Appearance.Translate("Could not retrieve this short code."); return; }
            }
            if(MarkerCode.Decode(code) is not { } point) { MarkStatus.Text=Appearance.Translate("Invalid marker code or unsupported location."); return; }
            if(saved==null && !await Sync()) return;
            if(await Sync(new { k=saved!.K, put=new[]{point} }))
            {
                Mode.SelectedIndex=2;
                if(markers.FirstOrDefault(m=>m.Id=="mark:"+point.Id) is { } site) { Select(site); Center(site); }
            }
        };
        SendPoint.Click += async (_,_) =>
        {
            if(Recipient.SelectedItem is not DesktopSettings.Contact friend ||
                !owner.Preferences.Contacts.Contains(friend)) { MarkStatus.Text=Appearance.Translate("Select a current friend first."); return; }
            if(MakeCode() is not string code) return;
            SendPoint.IsEnabled=false;
            try
            {
                var response=await owner.Preferences.relay.Call("friends/marker",new {to=new[]{friend.Id},code});
                MarkStatus.Text=response.Field("sent").Num()+response.Field("waiting").Num()>0 ? Appearance.Translate("Marker sent to ")+friend.Name : Appearance.Translate("Could not reach this friend.");
            }
            catch(Exception e) when(NetworkError(e)) { MarkStatus.Text=e.Message; }
            finally { SendPoint.IsEnabled=true; }
        };
    }

    private static bool NetworkError(Exception e) => e is HttpRequestException or JsonException or OperationCanceledException or InvalidOperationException;
    private string? MakeCode()
    {
        var code=selected==null ? null : MarkerCode.Encode(selected,Now,MarkerName.Text??selected.Name,Note.Text??"");
        ShareCode.Text=code??"";
        MarkStatus.Text=code==null ? Appearance.Translate("Select a point on the map first.") : Appearance.Translate("Code includes this point, its name and a shortened note.");
        ShareCode.SelectAll();
        return code;
    }

    internal void Review(string code)
    {
        owner.MapPage.IsVisible=true;
        owner.MapPage.IsSelected=true;
        Mode.SelectedIndex=3;
        ShareCode.Text=code;
        if(MarkerCode.Decode(code)?.Convert() is { } point)
            MarkStatus.Text=$"{Appearance.Translate("Shared marker")} · {point.Name} · {point.Context}. {Appearance.Translate("Choose Import code to save.")}";
    }

    internal void Track(Snapshot snapshot)
    {
        var now=Now;
        if(owner.MapPage.IsSelected && selected?.Local==true && now>=nextSun)
        {
            nextSun=now+30;
            Select(selected);
        }
        var currentShard=snapshot.Live?.Game?.Shard ?? snapshot.Shard;
        if(shard!=currentShard)
        {
            Ask(null);
            asked.Clear();
            shard=currentShard;
            reports.Clear();
            warned=null;
            lastPosition=null;
            DangerRows.Children.Clear();
            DangerState.Text="";
            nextCheck=0;
        }
        if(reports.RemoveAll(d=>d.Until<=now)>0) ShowReports();
        if(asked.Count>80)
            foreach(var expired in asked.Where(p=>p.Value<=now).Select(p=>p.Key).ToArray()) asked.Remove(expired);
        if(MonitorDanger.IsChecked==true && now>=nextCheck && !loadingReports) Fetch();
        var eventAt=snapshot.Events?.LastOrDefault(e=>e.Type=="actor_dead")?.T;
        var here=StarAtlas.Locate(snapshot,now);
        if(eventAt is double at && at>lastDeath && now-at<20)
        {
            lastDeath=at;
            var position=now-lastPositionAt<20 ? lastPosition : here;
            if(position!=null && !position.IsBody)
                death=SavedPoint.Create(position,at,"Death · "+OperationData.Stamp(at),"Last known position · "+position.Name);
        }
        if(here!=null && snapshot.Live!=null) { lastPosition=here; lastPositionAt=now; }
        if(death!=null && !syncing && now>retryAt && owner.Feeds.BaseAddress!=null) _=RememberDeath(death);
        var target=StarAtlas.Resolve(snapshot.Live?.Vehicle?.Qt?.Dest??snapshot.Nav?.To,here?.SystemId);
        var danger=reports.FirstOrDefault(d=>d.Near(here,now)) ?? reports.FirstOrDefault(d=>d.Near(target,now));
        if(prompt!=null && !reports.Contains(prompt)) Ask(null);
        if(prompt==null && owner.MapPage.IsSelected && owner.Preferences.relay.Online &&
            reports.FirstOrDefault(d=>d.Id.Length>0 && d.B==null && d.Kind!="trap" && d.Near(here,now) && asked.GetValueOrDefault(d.Id)<now) is {} question)
            Ask(question);
        if(danger==null) { warned=null; return; }
        bool nearby=danger.Near(here,now);
        var key=$"{danger.A.Id}|{danger.B?.Id}|{danger.Kind}|{nearby}";
        if(warned!=key)
        {
            owner.Preferences.Danger(danger.Kind,nearby);
            owner.Feedback($"{danger.Kind} reported near {(nearby ? here : target)!.Name}");
        }
        warned=key;
    }

    private async Task RememberDeath(SavedPoint point)
    {
        if(saved==null && !await Sync()) return;
        if(await Sync(new { k=saved!.K,put=new[]{point} }) && death==point) death=null;
    }

    private async void Fetch(bool send=false)
    {
        if(loadingReports) return;
        if(string.IsNullOrWhiteSpace(shard)) { DangerState.Text=Appearance.Translate("Waiting for a game shard."); nextCheck=Now+60; return; }
        if(send && (selected==null || !StarAtlas.Index.ContainsKey(selected.Id)))
        { DangerState.Text=Appearance.Translate("Select a named game location first."); return; }
        loadingReports=true;
        GetDanger.IsEnabled=PostDanger.IsEnabled=false;
        DangerState.Text=send?Appearance.Translate("Posting report…"):Appearance.Translate("Fetching reports…");
        try
        {
            if(send)
            {
                var response=await owner.Preferences.relay.Hazards(Kinds[DangerKind.SelectedIndex],selected!.Id,shard);
                if(response.Field("rid").ToString() is {Length:>0} mine) asked[mine]=Now+7200;
                DangerState.Text=Appearance.Translate("Report posted. Refresh to see the list.");
                return;
            }
            var data=await owner.Preferences.relay.Hazards(null,null,null);
            reports.Clear();
            reports.AddRange(ForShard(data,shard,Now).Take(80));
            if(prompt!=null) Ask(reports.FirstOrDefault(d=>d.Id==prompt.Id));
            ShowReports();
        }
        catch(Exception ex) when(NetworkError(ex)) { DangerState.Text=ex.Message; }
        finally { loadingReports=false; GetDanger.IsEnabled=PostDanger.IsEnabled=true; nextCheck=Now+60; }
    }

    private void ShowReports()
    {
        DangerRows.Children.Clear();
        foreach(var item in reports)
        {
            var (a,b,kind,_,id)=item;
            var button=new Button { Content=$"{kind} · {a.Name}"+(b==null?"":" → "+b.Name) };
            button.Click+=(_,_)=>{ Select(a); Center(a); };
            var row=new WrapPanel();
            row.Children.Add(button);
            if(id!="" && kind!="trap")
            {
                var confirm=new Button {Content=Appearance.Translate("Review danger")};
                confirm.Click+=(_,_)=>Ask(item);
                row.Children.Add(confirm);
            }
            DangerRows.Children.Add(row);
        }
        DangerState.Text=$"{reports.Count} {Appearance.Translate("active reports on this shard")} · {DateTime.Now:HH:mm}";
    }
}
