using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Controls;

namespace SpoonerSystems.Desktop;

internal sealed partial class DesktopSettings
{
    internal SocialClient relay = null!;
    internal sealed record Contact(string Id,string Name) { public override string ToString() => Name; }
    internal Contact[] Contacts => profile.Friends.Select(f=>new Contact(f.Key,f.Value)).ToArray();
    internal void Danger(string kind,bool nearby) => alerts.Danger(Environment.TickCount64/1000d,kind,nearby);
    private SocialProfile profile = null!;
    private CancellationTokenSource? signing;
    private readonly TextBlock socialStatus = Label(Appearance.Translate("Offline")), identity = Label(""), partyStatus = Label("");
    private readonly StackPanel inbox = Stack(), contacts = Stack(), partyRows = Stack(), card = Stack(), groups = Stack();
    private readonly TextBox pilot = Field("Pilot name",24), friendCode = Field("Friend code",12), teamCode = Field("Party code",8);
    private readonly CheckBox shareFleet = new() { IsEnabled=false, Content=Appearance.Translate("Share my ship, named location and shard with this party") };
    private readonly HashSet<string> online = [];
    private readonly Dictionary<string,Control> notices = [];
    private static TextBox Field(string hint,int max=64) => new() { PlaceholderText = Appearance.Translate(hint),MaxLength=max,Width=200 };
    private static bool Yes(JsonElement obj,string key) => obj.Field(key).ValueKind == JsonValueKind.True;
    private bool socialBusy;
    private void SaveSocial() => main.Keep("social",profile);
    private void Social(Func<Task> work,string done="Done")
    {
        if (socialBusy) return;
        socialBusy = true;
        socialStatus.Text = Appearance.Translate("Working…");
        Run(socialStatus,async () =>
        {
            try { await work(); socialStatus.Text = done; }
            finally { socialBusy=false; RefreshFriends(); }
        });
    }

    private Control SocialPanel()
    {
        profile = main.ReadDesk<SocialProfile>("social");
        profile.Friends ??= [];
        relay = new(profile,SaveSocial);
        relay.Message += OnMessage;
        relay.Members += PartyMembers;
        relay.Status += text => socialStatus.Text = text;
        var beaconRows = Stack();
        pilot.Text = profile.Name;
        void SaveName() { profile.Name = string.IsNullOrWhiteSpace(pilot.Text) ? "Pilot" : pilot.Text.Trim(); SaveSocial(); }
        void Connect(string? provider)
        {
            Social(async () =>
            {
                SaveName();
                if (provider == null) await relay.Connect();
                else
                {
                    signing = new();
                    try
                    {
                        await relay.SignIn(provider,(url,code) =>
                        {
                            socialStatus.Text = Appearance.Translate("Complete sign-in in your browser · ")+code;
                            main.OpenLocal(url);
                        },signing.Token);
                    }
                    finally { signing.Dispose(); signing=null; }
                }
            },"Connected");
        }
        void Disconnect()
        {
            signing?.Cancel();
            relay.Disconnect();
            online.Clear(); notices.Clear(); inbox.Children.Clear(); groups.Children.Clear(); card.Children.Clear();
            organizations.Children.Clear(); admin.Children.Clear(); beaconRows.Children.Clear();
            socialStatus.Text=Appearance.Translate("Offline");
            RefreshFriends();
        }
        var kinds = SocialClient.Kinds;
        var beacon = Choice("Beacon type",kinds,0,_=>{});
        var place = Field("Location (optional)",90);
        var hidden = Check("Appear offline",profile.Hidden,v => {profile.Hidden=v; SaveSocial(); if (relay.Online) Run(socialStatus,async()=>await relay.Publish());});
        var requests = Check("Receive friend requests",profile.Requests,v => {profile.Requests=v; SaveSocial(); if (relay.Online) Run(socialStatus,async()=>await relay.Publish());});
        RefreshFriends();
        var top = Card("Social and account",Label(Appearance.Translate("Connect to share your pilot name, device ID, contacts and presence with the Spooner party service. Sign-in is optional. Party location sharing is optional.")),
            Row(pilot,Command("Connect",()=>Connect(null),true),Command("Discord",()=>Connect("discord")),Command("Twitch",()=>Connect("twitch")),
                Command("Disconnect",Disconnect),Command("Sign out",()=>Social(async()=>{ Disconnect(); await relay.SignOut(); },Appearance.Translate("Signed out")))),
            identity,Row(hidden,requests,Command("Organizations",()=>Select("Orgs"))),socialStatus,inbox);
        var friends = Card("Friends",Row(friendCode,Command("Send request",()=>Social(async()=>
        {
            var code=friendCode.Text?.Replace("-","").Trim().ToUpperInvariant() ?? "";
            if(!Regex.IsMatch(code,@"\A[A-Z0-9]{8}\z")) throw new InvalidOperationException(Appearance.Translate("Enter an eight-character friend code."));
            await relay.Call("friends/request",new {toCode=code});
            friendCode.Text="";
        },Appearance.Translate("Request sent")))),card,contacts);
        shareFleet.IsCheckedChanged+=(_,_)=>{ if(shareFleet.IsChecked!=true) relay.SharedState=new {}; };
        var party = Card("Party",partyStatus,shareFleet,Row(Command("Start",()=>Social(()=>relay.Party(null))),
            teamCode,Command("Join",()=>Social(()=>relay.Party(teamCode.Text ?? ""))),
            Command("Leave",()=>Social(()=>relay.PartyAction("leave")))),partyRows,
            Label(Appearance.Translate("Send your party code and optional location to all friends.")),Row(beacon,place,
            Command("Send beacon to all friends",()=>Social(async()=>
            {
                if(relay.PartyCode==null) throw new InvalidOperationException(Appearance.Translate("Start or join a party first."));
                var kind=kinds[beacon.SelectedIndex];
                var b=await relay.Call("friends/beacon",new {asks=true,kind,code=relay.PartyCode,to=profile.Friends.Keys,place=place.Text??""});
                var bid=b.Str("bid");
                if(bid=="") return;
                Control? row=null;
                row=Row(Label($"{kind} · {b.Str("sent")} {Appearance.Translate("notified")}"),Command("Close beacon",()=>Social(async()=>
                {
                    await relay.Call("friends/beaconend",new {bid});
                    beaconRows.Children.Remove(row!);
                })));
                beaconRows.Children.Add(row);
            },Appearance.Translate("Beacon sent")))),beaconRows);
        return Stack(top,party,friends,LfgPanel());
    }

    private void RefreshFriends()
    {
        identity.Text = $"{profile.Account ?? Appearance.Translate("Guest")}   ·   {(relay.Online ? Appearance.Translate("Friend code   ")+relay.Code : Appearance.Translate("Disconnected"))}";
        partyStatus.Text = relay.PartyCode == null ? Appearance.Translate("No active party") : Appearance.Translate("Party code   ")+relay.PartyCode;
        contacts.Children.Clear();
        foreach(var (id,name) in profile.Friends.OrderByDescending(p=>online.Contains(p.Key)).ThenBy(p=>p.Value))
        {
            contacts.Children.Add(Row(Label((online.Contains(id)?"●  ":"○  ")+name),Command("Pilot card",()=>ShowCard(id,name)),
                Command("Invite",()=>Social(async()=>
                {
                    if (relay.PartyCode==null) throw new InvalidOperationException(Appearance.Translate("Start or join a party first."));
                    await relay.Call("friends/invite",new {to=id,code=relay.PartyCode});
                },Appearance.Translate("Invitation sent"))), Command("Ask to join",()=>Social(async()=>
                {
                    if (relay.PartyCode != null) throw new InvalidOperationException(Appearance.Translate("Leave the current party first."));
                    var reply = await relay.Call("friends/joinask",new {to=id});
                    if (reply.Str("code") is {Length:>0} code) await relay.Party(code);
                }))));
        }
    }

    private void ShowCard(string id,string name) => Social(async()=>
    {
        var c=(await relay.Call("friends/card",new {to=id,name})).Field("card");
        card.Children.Clear();
        card.Children.Add(Label($"{c.Str("name")}    {c.Field("org").Str("tag")}   {c.Str("bio")}"));
        foreach(var key in new[]{"thumbs","rep","reputation","stats","thanks","helped","badges"})
        {
            var data=c.Field(key);
            if (data.ValueKind==JsonValueKind.Object)
                card.Children.Add(Label(string.Join("   ·   ",data.EnumerateObject().Where(p=>p.Value.ValueKind==JsonValueKind.Number).Select(p=>$"{p.Name} {p.Value}"))));
            else if(data.ValueKind==JsonValueKind.Number) card.Children.Add(Label($"{key}  {data}"));
        }
        foreach (var review in c.Rows("reviews").Take(4))
            card.Children.Add(Label($"{review.Str("k")}   ·   {review.Str("as")}   ·   {review.Str("how")}"));
        foreach (var badge in c.Rows("badges").Take(12))
            card.Children.Add(Label(badge.ValueKind == JsonValueKind.String ? badge.ToString() : badge.Str("name")));
        card.Children.Add(Row(Command("Close card",card.Children.Clear),Command("Remove friend",()=>Social(async()=>
        {
            await relay.Call("friends/remove",new {to=id});
            profile.Friends.Remove(id); SaveSocial(); card.Children.Clear();
        })),Command("Block",()=>Social(async()=>
        {
            await relay.Call("friends/block",new {to=id,name});
            profile.Friends.Remove(id); SaveSocial(); card.Children.Clear();
        }))));
    });

    private void PartyMembers(JsonElement doc)
    {
        partyRows.Children.Clear();
        shareFleet.IsEnabled=relay.PartyCode!=null;
        if(!shareFleet.IsEnabled) shareFleet.IsChecked=false;
        main.Navigation.SetParty(doc);
        partyStatus.Text = relay.PartyCode == null ? Appearance.Translate("No active party") : Appearance.Translate("Party code   ")+relay.PartyCode;
        foreach(var person in doc.Rows("members"))
        {
            var id=person.Str("id");
            bool leader=id==doc.Str("leader");
            var row=Row(Label(person.Str("name")+(leader?Appearance.Translate("  ·  Leader"):"")));
            var state=person.Field("state");
            var place=NavigationView.PartyLocation(person);
            if(state.Str("ship")!="") row.Children.Add(Label(state.Str("ship")));
            if(place!=null) row.Children.Add(Command(place.Name,()=>main.Navigation.OpenParty(place)));
            if(state.Str("model") is {Length:>0} model && !main.Shell.Lite)
            {
                var view=new HologramView {Height=200,Width=340};
                view.Selector.IsVisible=false;
                var inspect=new Expander {Header=Appearance.Translate("Inspect ship"),Content=view};
                inspect.Expanded+=(_,_)=>view.Inspect(model);
                row.Children.Add(inspect);
            }
            if (!leader && relay.IsLeader(doc))
            {
                row.Children.Add(Command("Promote",()=>Social(()=>relay.PartyAction("promote",id))));
                row.Children.Add(Command("Remove",()=>Social(()=>relay.PartyAction("kick",id))));
            }
            partyRows.Children.Add(row);
        }
    }

    private void ClearNotice(string id)
    {
        if(notices.Remove(id,out var row)) inbox.Children.Remove(row);
        main.ReceiveNotification(JsonSerializer.SerializeToElement(new {type="overlay-done",id}));
    }

    private void OnMessage(JsonElement m)
    {
        var type=m.Str("type");
        string from=m.Str("from") is {Length:>0} sender ? sender : m.Str("fid"), name=m.Str("name");
        string bid=m.Str("bid"), code=m.Str("code");
        switch(type)
        {
            case "presence":
                var now=m.Rows("online").Select(x=>x.Str("fid")).ToHashSet();
                if(!online.SetEquals(now)) { online.Clear();online.UnionWith(now); RefreshFriends(); }
                return;
            case "added": profile.Friends[from]=name; SaveSocial(); ClearNotice("request"+from); RefreshFriends(); return;
            case "unfriended": profile.Friends.Remove(from); SaveSocial(); RefreshFriends(); return;
            case "friends": relay.UpdateFriends(m.Field("friends")); RefreshFriends(); return;
            case "reqdone": ClearNotice("request"+from);return;
            case "beaconend": ClearNotice("beacon"+bid);return;
            case "beacon" when !profile.Friends.ContainsKey(from) && !Yes(m,"inParty") && m.Str("org")=="": return;
            case "offerno": socialStatus.Text = name + Appearance.Translate(" declined or closed the beacon."); return;
            case "joinno": socialStatus.Text = name + Appearance.Translate(" declined the join request."); return;
            case "answer": socialStatus.Text = name + (Yes(m,"yes") ? Appearance.Translate(" is joining.") : Appearance.Translate(" declined.")); return;
            case "marker" when profile.Friends.ContainsKey(from) || Yes(m,"inParty"):
                if(MarkerCode.Decode(code)!=null) inbox.Children.Add(Row(Label(Appearance.Translate("Marker from ")+name),
                    Command("Review marker",()=>main.Navigation.Review(code))));
                return;
            case "request" when !profile.Requests: return;
            case "invite" when !profile.Friends.ContainsKey(from) && m.Str("via") is not ("op" or "lfg"): return;
            case "request" or "invite" or "joinask" or "joinok" or "beacon" or "beaconoffer" or "helped" or "offeryes": break;
            default:
                if(m.Str("text") is {Length:>0} text) socialStatus.Text=text;
                return;
        }
        var id=type+(type=="helped"?m.Str("id"):bid!=""?bid:from)+(type=="beaconoffer"?from:"");
        if(notices.ContainsKey(id)) return;
        var title=type switch {"request"=>"Friend request","joinask"=>"Party request","helped"=>"Rate assistance","beaconoffer"=>"Offer of help","beacon"=>m.Str("kind")+" beacon",_=>"Party invitation"};
        void Respond(bool yes) => Social(async()=>
        {
            switch(type)
            {
                case "request":
                    await relay.Call(yes?"friends/accept":"friends/decline",new {to=from});
                    if(yes){ profile.Friends[from]=name; SaveSocial(); await relay.Publish(); }
                    break;
                case "joinask": await relay.Call("friends/joinreply",new {rid=m.Str("rid"),yes});break;
                case "beaconoffer": await relay.Call("friends/offer",new {bid,to=from,yes}); break;
                case "beacon":
                    if (!yes) break;
                    if (Yes(m,"inParty")) await relay.Call("friends/onmyway",new {to=from,bid});
                    else if (Yes(m,"offer")) await relay.Call("friends/answer",new {bid,to=from,yes});
                    else
                    {
                        await relay.Party(code);
                        await relay.Call("friends/answer",new {to=from,yes});
                    }
                    break;
                default:
                    if(yes) await relay.Party(code);
                    if(type=="invite") await relay.Call("friends/answer",new {to=from,yes});
                    break;
            }
            ClearNotice(id);
        });
        void Rate(string? how) => Social(async()=>
        {
            await relay.RateHelp(m.Str("id"),how);
            ClearNotice(id);
        },how == null ? "Dismissed" : "Rating submitted");
        var row=Row(Label($"{title} · {name}  {m.Str("place")}"));
        if (type=="helped")
        {
            row.Children.Add(Label(Appearance.Translate("Your rating appears on their profile.")));
            row.Children.Add(Command("Good",()=>Rate("up")));
            row.Children.Add(Command("Poor",()=>Rate("down")));
            row.Children.Add(Command("Never arrived",()=>Rate("none")));
            row.Children.Add(Command("Dismiss",()=>Rate(null)));
        }
        else
        {
            var accept = type!="beacon" ? "Accept" : Yes(m,"inParty") ? "On my way" : Yes(m,"offer") ? "Offer help" : "Join party";
            row.Children.Add(Command(accept,()=>Respond(true),true));
            row.Children.Add(Command(type is "beacon" or "joinok" or "offeryes" ? "Dismiss" : "Decline",()=>Respond(false)));
        }
        if(notices.Count>=40) ClearNotice(notices.Keys.First());
        notices[id]=row; inbox.Children.Insert(0,row);
        main.ReceiveNotification(JsonSerializer.SerializeToElement(new {type="overlay",origin="native",title,id,name,kind=m.Str("kind"),place=m.Str("place"),what="Respond in Systems → Social"}));
    }
}
