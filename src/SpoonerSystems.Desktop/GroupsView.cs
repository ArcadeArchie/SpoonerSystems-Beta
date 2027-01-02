using System.Text.Json;
using Avalonia.Controls;

namespace SpoonerSystems.Desktop;

internal sealed partial class DesktopSettings
{
    private readonly StackPanel organizations = Stack(), admin = Stack();
    private readonly TextBlock orgState = Label(Appearance.Translate("Connect from Social to browse organizations."));
    private static readonly string[] Policies = ["apply","open","invite"];
    private static readonly string[] Activities = ["mining","salvage","hauling","bounty","piracy","dungeon","raid","missions"];

    private Control LfgPanel()
    {
        string[] systems = ["stanton","pyro","nyx"];
        var build = Field("Build",24);
        build.Text = "LIVE";
        var act = Choice("Activity",Activities,0,_=>{});
        var system = Choice("System",systems,0,_=>{});
        var msg = Field("Group description",140);
        var count = new NumericUpDown { Minimum=2, Maximum=24, Width=95, Value=4 };
        var audience=Choice("Group visibility",["Public","Friends only","Organization only"],0,_=>{});
        var mic = new CheckBox { Content = Appearance.Translate("Mic") };
        async Task Load()
        {
            var data=await relay.Call("lfg/list",new {build=build.Text});
            groups.Children.Clear();
            foreach(var item in data.Rows("mine").Concat(data.Rows("groups")).DistinctBy(x=>x.Str("id")))
            {
                var id=item.Str("id");
                Button Do(string label,string action,object args) => Command(label,()=>Social(async()=>
                {
                    await relay.Call("lfg/"+action,args);
                    await Load();
                }));
                var row=Row(Label($"{item.Str("act")}   ·   {item.Str("sys")}   ·   {item.Str("owner")}    {item.Str("n")} / {item.Str("size")}"));
                if(item.Str("role")=="owner") row.Children.Add(Do("Close listing","close",new {id}));
                else if(item.Str("role")=="member") row.Children.Add(Do("Leave","leave",new {id}));
                else row.Children.Add(Do("Apply","apply",new {id,build=build.Text}));
                groups.Children.Add(Stack(row,Label(item.Str("msg"))));
                foreach(var who in item.Rows("applicants"))
                {
                    var to=who.Str("fid");
                    groups.Children.Add(Row(Label(who.Str("name")),Do("Accept","answer",new {id,to,yes=true}),Do("Decline","answer",new {id,to,yes=false})));
                }
                foreach(var who in item.Rows("members"))
                {
                    var to=who.Str("fid");
                    var line=Row(Label(who.Str("name")+" · "+who.Str("role")));
                    if(relay.PartyCode != null && relay.CanInvite && relay.Self!=to) line.Children.Add(Do("Invite to party","invite",new {id,to,code=relay.PartyCode}));
                    groups.Children.Add(line);
                }
            }
            if (groups.Children.Count==0) groups.Children.Add(Label(Appearance.Translate("No listings for this build.")));
        }
        return Card("Looking for group",Row(build,Command("Browse groups",()=>Social(Load))),
            Row(act,system,count,mic,msg,audience,Command("Post group",()=>Social(async()=>
            {
                var vis=audience.SelectedIndex switch {0=>"all",1=>"friends",_=>"org"};
                var data=new Dictionary<string,object?> {["act"]=Activities[act.SelectedIndex],["sys"]=systems[system.SelectedIndex],
                    ["msg"]=msg.Text??"",["mic"]=mic.IsChecked==true,["when"]="now",["size"]=count.Value,
                    ["roles"]=Array.Empty<string>(),["build"]=build.Text,["vis"]=vis};
                if(vis=="org") data["to"]=await relay.OrgFriends();
                await relay.Call("lfg/create",data);
                await Load();
            }))),groups);
    }

    private Control OrgPanel()
    {
        var query=Field("Organization name or tag");
        var name=Field("Organization name");
        var tag=Field("Tag",5);
        var line=Field("Recruitment line",140);
        var policy=Choice("Recruitment policy",Policies,0,_=>{});
        return Stack(Card("Organizations",Row(Command("My organizations",()=>LoadOrgs(true),true),
            query,Command("Find",()=>LoadOrgs(false,query.Text)),Command("Social",()=>Select("Social"))),orgState,automaticParties,Label("Hosting uses your current party or creates one, then invites everyone going."),organizations,admin),
            Card("Create organization",Row(name,tag,line,policy,Command("Create",()=>OrgAction("create",new
            {
                name=name.Text,tag=tag.Text?.Trim().ToUpperInvariant(),motto="",ask="",line=line.Text??"",join=Policies[policy.SelectedIndex],
                acts=Array.Empty<string>(),color="#5fd8f5",region="any",lang="en",times=Array.Empty<string>()
            })))));
    }

    private void OrgAction(string action,object body) => Run(orgState,async()=>
    {
        orgState.Text=Appearance.Translate("Updating organization…");
        await relay.Call("org/"+action,body);
        LoadOrgs(true);
    });

    private void LoadOrgs(bool mine,string? query=null) => Run(orgState,async()=>
    {
        orgState.Text=Appearance.Translate("Loading…");
        var data=mine ? await relay.Call("org/me",new {}) : await relay.Call("org/find",new {q=query??"",take=30,skip=0,own=true,sort="online"});
        organizations.Children.Clear();
        admin.Children.Clear();
        foreach(var invite in data.Rows("invites"))
        {
            var id=invite.Str("id");
            organizations.Children.Add(Row(Label(Appearance.Translate("Invitation · ")+invite.Str("name")),
                Command("Accept",()=>OrgAction("reply",new {id,yes=true})),Command("Decline",()=>OrgAction("reply",new {id,yes=false}))));
        }
        foreach(var org in data.Rows("orgs"))
        {
            var id=org.Str("id");
            organizations.Children.Add(Row(Command($"{org.Str("tag")}   /   {org.Str("name")}",()=>Run(orgState,async()=>
            {
                var details=mine ? org : (await relay.Call("org/view",new {id})).Field("org");
                ShowOrganization(details,mine);
            })),Label($"{org.Str("line")}   ·   {org.Str("join")}")));
        }
        orgState.Text=organizations.Children.Count==0 ? Appearance.Translate("No organizations found.") : Appearance.Translate("Select an organization to see its roster.");
    });

    private void ShowOrganization(JsonElement org,bool mine)
    {
        admin.Children.Clear();
        var id=org.Str("id");
        admin.Children.Add(Label(org.Str("name")+"   ·   "+org.Str("motto"),"section"));
        foreach (var entry in org.Rows("log").Reverse().Take(40))
        {
            var marker = entry.Field("m");
            if (marker.Str("s") is {Length:>0} code)
                admin.Children.Add(Row(Label(entry.Str("t")),
                    Command("Review marker",()=>main.Navigation.Review(code))));
        }
        if (!mine)
        {
            var reason=Field("Message to recruiters",240);
            admin.Children.Add(Row(reason,Command("Join or apply",()=>OrgAction("apply",new {id,msg=reason.Text??""})),
                Command("Withdraw",()=>OrgAction("withdraw",new {id}))));
        }
        var ranks=org.Rows("ranks").ToArray();
        var me=org.Field("mine");
        bool leader=mine && Yes(me,"leader");
        bool Can(string permission) => leader || mine && me.Rows("can").Any(p=>p.ToString()==permission);
        var confirm=Stack();
        admin.Children.Add(confirm);
        Button Confirm(string caption,string action,object data,string target) => Command(caption+"…",()=>
        {
            confirm.Children.Clear();
            confirm.Children.Add(Row(Label($"{caption} · {target}"),Command("Confirm",()=>
            {
                confirm.Children.Clear();
                OrgAction(action,data);
            }),Command("Cancel",confirm.Children.Clear)));
        });
        if (mine)
        {
            admin.Children.Add(Diplomacy(org,Can("diplo")));
            ShowOrgProgress(org);
            admin.Children.Add(Calendar(org,Can("ops")));
            OrgTools(org,Can);
            var hidden=Yes(me,"hide");
            var actions=Row(Command(hidden?"Show in player search":"Hide in player search",()=>OrgAction("hideme",new {id,on=!hidden})));
            if(me.Str("slot")!="main") actions.Children.Add(Command("Make main organization",()=>OrgAction("main",new {id})));
            admin.Children.Add(actions);
        }
        if (Can("page"))
        {
            var line=Field("Recruitment line",140);
            line.Text=org.Str("line");
            var policy=Choice("Recruitment policy",Policies,Array.IndexOf(Policies,org.Str("join")),_=>{});
            admin.Children.Add(Row(line,policy,Command("Update recruiting",()=>OrgAction("edit",new {id,line=line.Text,join=Policies[policy.SelectedIndex]}))));
        }
        if (Can("invite") || Can("apps"))
        {
            var friends=profile.Friends.ToArray();
            if(friends.Length>0)
            {
                var invite=Choice("Friend",friends.Select(p=>p.Value).ToArray(),0,_=>{});
                admin.Children.Add(Row(invite,Command("Invite",()=>OrgAction("invite",new {id,to=friends[invite.SelectedIndex].Key}))));
            }
        }
        if (Can("apps")) foreach(var applicant in org.Rows("apps"))
        {
            var to=applicant.Str("fid");
            admin.Children.Add(Row(Label($"{applicant.Str("name")}   {applicant.Str("msg")}"),
                Command("Accept",()=>OrgAction("answer",new {id,to,yes=true})),Command("Decline",()=>OrgAction("answer",new {id,to,yes=false}))));
        }
        var myRank=Array.FindIndex(ranks,r=>r.Str("id")==me.Str("rank"));
        string[] defaults=["","command","pilot","gunner","miner","salvage","hauler","medic","engineer","bounty","scout","fps","logistics","trader"];
        var roles=defaults.Select(r=>(Id:r,Name:r==""?"No role":r))
            .Concat(org.Rows("roleTypes").Select(r=>(Id:r.Str("id"),Name:r.Str("name")))).ToArray();
        if (Can("roles"))
        {
            var role=Field("New role name",24);
            admin.Children.Add(Row(role,Command("Add role",()=>OrgAction("roletype",new {id,act="add",name=role.Text?.Trim()}))));
        }
        foreach(var member in org.Rows("members"))
        {
            var to=member.Str("fid");
            int rank=Array.FindIndex(ranks,r=>r.Str("id")==member.Str("rank"));
            var row=Row(Label(member.Str("name")+"   ·   "+(rank<0?Appearance.Translate("Member"):ranks[rank].Str("name"))+"  "+member.Str("role")));
            bool self=Yes(member,"me") || to==relay.Self;
            bool junior=mine && !self && myRank>=0 && rank>myRank;
            if(junior && Can("promote"))
            {
                var choose=Choice("Rank",ranks.Skip(myRank+1).Select(r=>r.Str("name")).ToArray(),rank-myRank-1,_=>{});
                row.Children.Add(choose);
                row.Children.Add(Command("Set rank",()=>OrgAction("rank",new {id,to,rank=ranks[myRank+1+choose.SelectedIndex].Field("id")})));
            }
            if (mine && (self && Yes(me,"ownRole") || (self || junior) && Can("roles")))
            {
                var role=Choice("Role",roles.Select(r=>r.Name).ToArray(),Array.FindIndex(roles,r=>r.Id==member.Str("role")),_=>{});
                row.Children.Add(role);
                row.Children.Add(Command("Set role",()=>
                {
                    var value=roles[role.SelectedIndex].Id;
                    if(self) OrgAction("role",new {id,role=value});
                    else OrgAction("role",new {id,to,role=value});
                }));
            }
            if(junior && Can("kick")) row.Children.Add(Confirm(Appearance.Translate("Remove member"),"kick",new {id,to},member.Str("name")));
            if(junior && Can("ban")) row.Children.Add(Confirm(Appearance.Translate("Ban member"),"ban",new {id,to,why=""},member.Str("name")));
            if(junior && leader) row.Children.Add(Confirm(Appearance.Translate("Transfer leadership"),"lead",new {id,to},member.Str("name")));
            admin.Children.Add(row);
        }
        if(Can("ban")) foreach(var ban in org.Rows("bans"))
            admin.Children.Add(Row(Label(ban.Str("name")+" · "+ban.Str("why")),
                Confirm(Appearance.Translate("Lift ban"),"unban",new {id,to=ban.Str("key")},ban.Str("name"))));
        if (mine && !leader) admin.Children.Add(Confirm(Appearance.Translate("Leave organization"),"leave",new {id},org.Str("name")));
    }
}
