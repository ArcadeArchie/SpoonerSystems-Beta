using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Desktop;

internal sealed class SocialProfile
{
    public string Device { get; set; } = RandomNumberGenerator.GetHexString(24,true);
    public string DangerId { get; set; } = RandomNumberGenerator.GetHexString(32,true);
    public string Name { get; set; } = "Pilot";
    public string? Account { get; set; }
    public string? Session { get; set; }
    public string? Salt { get; set; }
    public Dictionary<string,string> Friends { get; set; } = [];
    public bool Hidden { get; set; }
    public bool Requests { get; set; } = true;
}

internal sealed partial class SocialClient : IDisposable
{
    private readonly HttpClient http;
    private readonly SocialProfile profile;
    private readonly Action persist;
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? link, party;
    private string? fid,token,partyId,partyKey;
    internal string? Code { get; private set; }
    internal object SharedState { get; set; } = new {};
    internal string? PartyCode { get; private set; }
    internal string? MemberId => partyId;
    internal string? Self => fid;
    internal bool Online => token != null;
    internal bool IsLeader(JsonElement snapshot) => partyId != null && snapshot.Str("leader")==partyId;
    internal static readonly string[] Kinds = ["medical","fight","mining","refuel","hauling","taxi"];
    internal event Action<JsonElement>? Message;
    internal event Action<JsonElement>? Members;
    internal event Action<string>? Status;
    internal SocialClient(SocialProfile profile,Action save,HttpMessageHandler? fixture=null)
    {
        this.profile = profile;
        persist = save;
        http = new(fixture ?? new HttpClientHandler { AllowAutoRedirect = false,UseCookies = false })
        {
            BaseAddress = new("https://party.citizenspooner.com/"),
            Timeout = TimeSpan.FromSeconds(25),MaxResponseContentBufferSize = 2_000_000
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("SpoonerSystems");
    }

    private static string Protect(string text,bool save)
    {
        var scope = DataProtectionScope.CurrentUser;
        var salt = "SpoonerSystems desktop social"u8.ToArray();
        return save ? Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(text),salt,scope)) :
            Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(text),salt,scope));
    }
    private string? Session => string.IsNullOrEmpty(profile.Session) ? null : Protect(profile.Session,false);

    private async Task<JsonElement> Post(string path,object body,CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post,path) { Content = JsonContent.Create(body) };
        using var response = await http.SendAsync(request,cancel);
        var data = await response.Content.ReadFromJsonAsync<JsonElement>(cancel);
        if (!response.IsSuccessStatusCode || data.Str("error").Length > 0)
            throw new HttpRequestException(data.Str("error") is {Length:>0} error ? error[..Math.Min(error.Length,180)] : "Service unavailable.");
        return data;
    }

    private object[] Friends() => profile.Friends.Select(f => (object)new {fid=f.Key,name=f.Value}).ToArray();
    internal void UpdateFriends(JsonElement items)
    {
        if (items.ValueKind != JsonValueKind.Array) return;
        profile.Friends = items.Rows().Where(x=>Regex.IsMatch(x.Str("fid"),"^[a-f0-9]{16}$")).Take(1000)
            .GroupBy(x=>x.Str("fid")).ToDictionary(g=>g.Key,g=>g.First().Str("name"));
        persist();
    }

    internal static bool ValidAuthorizationUrl(string url) => Uri.TryCreate(url,UriKind.Absolute,out var address) &&
        address.Scheme == "https" && address.UserInfo == "" && address.IsDefaultPort &&
        address.Host is "party.citizenspooner.com" or "discord.com" or "www.discord.com" or "id.twitch.tv";

    internal async Task SignIn(string provider, Action<string,string> launch,CancellationToken cancel)
    {
        if (provider is not ("discord" or "twitch")) throw new ArgumentException(Appearance.Translate("Unsupported sign-in provider."));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel,lifetime.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var start = await Post("auth/start",new {provider},timeout.Token);
        if (!ValidAuthorizationUrl(start.Str("url"))) throw new InvalidDataException(Appearance.Translate("Unknown sign-in destination."));
        launch(start.Str("url"),start.Str("code"));
        while (true)
        {
            await Task.Delay(2000,timeout.Token);
            var result = await Post("auth/poll",new {state=start.Str("state"),poll=start.Str("poll"),
                device=profile.Device,friends=Friends(),session=Session},timeout.Token);
            if (result.Field("waiting").ValueKind == JsonValueKind.True) continue;
            if (result.Str("token") is not {Length:>0} session) throw new InvalidDataException(Appearance.Translate("Missing session."));
            profile.Session = Protect(session,true);
            profile.Account = result.Field("account").Str("name");
            UpdateFriends(result.Field("friends"));
            persist();
            await Connect();
            return;
        }
    }

    internal async Task SignOut()
    {
        Disconnect();
        try { if (Session is { } session) await Post("auth/signout",new {session},lifetime.Token); }
        finally { profile.Account = profile.Session = null; profile.Friends.Clear(); persist(); }
    }

    internal async Task Connect()
    {
        Disconnect();
        link = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var ct = link.Token;
        var data = await Post("friends/hello",new {device=profile.Device,name=profile.Name,offers=true,
            friends=profile.Friends.Keys,hidden=profile.Hidden,beacons=Kinds,serverBeacons=false,requests=profile.Requests,
            idle=Away,beats=true,session=Session,codeSalt=profile.Salt},ct);
        ct.ThrowIfCancellationRequested();
        if (data.Str("fid").Length==0 || data.Str("token").Length==0) throw new InvalidDataException(Appearance.Translate("No social session."));
        fid=data.Str("fid"); token=data.Str("token"); Code=data.Str("code");
        if (data.Field("signedOut").ValueKind == JsonValueKind.True) profile.Session = profile.Account = null;
        if (data.Field("account").ValueKind == JsonValueKind.Object)
        {
            profile.Account=data.Field("account").Str("name");
            UpdateFriends(data.Field("friends"));
        }
        persist();
        Status?.Invoke("Connected");
        _ = Listen($"friends/inbox?fid={Uri.EscapeDataString(fid)}&token={Uri.EscapeDataString(token)}",false,ct);
        _ = Heartbeat(ct);
    }

    internal async Task PublishPartyState()
    {
        if (party != null) await Post($"party/{PartyCode}/state",new {id=partyId,key=partyKey,name=profile.Name,state=SharedState},party.Token);
    }

    private async Task Heartbeat(CancellationToken ct)
    {
        long nextBeat=Environment.TickCount64+10000,refresh=0;
        string? lastState=null;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(1000,ct);
                if(Environment.TickCount64>=nextBeat)
                {
                    nextBeat=Environment.TickCount64+10000;
                    await Call("friends/update",new {idle=Away});
                }
                if(party!=null)
                {
                    var current=JsonSerializer.Serialize(SharedState);
                    if(current!=lastState || Environment.TickCount64>=refresh)
                    {
                        await PublishPartyState();
                        lastState=current;
                        refresh=Environment.TickCount64+10000;
                    }
                }
            }
            catch (Exception) when (ct.IsCancellationRequested) { break; }
            catch (Exception) { Status?.Invoke("Presence update failed. Reconnect if this persists."); }
        }
    }

    private async Task Listen(string path,bool team,CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var response = await http.GetAsync(path,HttpCompletionOption.ResponseHeadersRead,ct);
                response.EnsureSuccessStatusCode();
                using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(ct));
                string eventName="";
                while (await reader.ReadLineAsync(ct) is string line)
                {
                    if(line==""){eventName=""; continue;}
                    if(line.StartsWith("event:")) {eventName=line[6..].Trim(); continue;}
                    if (!line.StartsWith("data:") || line.Length > 1_000_000) continue;
                    var m = JsonSerializer.Deserialize<JsonElement>(line.AsSpan(5));
                    ct.ThrowIfCancellationRequested();
                    if (team)
                    {
                        if(eventName=="say")
                        {
                            if(m.Field("k") is {ValueKind:JsonValueKind.Number} key && key.TryGetInt32(out int index)
                                && index>=0 && index<Messages.Length && m.Str("from")!="")
                                Speech?.Invoke(m.Str("from"),index,m.Str("to"));
                            continue;
                        }
                        if(eventName is not ("" or "message")) continue;
                        if (m.Field("ended").ValueKind == JsonValueKind.True || !m.Rows("members").Any(x=>x.Str("id")==partyId))
                        { EndParty(); return; }
                        Roster=m;
                        Members?.Invoke(m);
                    }
                    else Message?.Invoke(m);
                }
            }
            catch (Exception) when (ct.IsCancellationRequested) { return; }
            catch (Exception) { Status?.Invoke("Social feed interrupted. Retrying…"); }
            try { await Task.Delay(5000,ct); } catch (OperationCanceledException) { return; }
        }
    }

    internal Task<JsonElement> Call(string path,object data)
    {
        if (!Online || link == null) throw new InvalidOperationException(Appearance.Translate("Connect to Social first."));
        var doc = JsonSerializer.SerializeToNode(data)!.AsObject();
        doc["fid"]=fid; doc["token"]=token;
        return Post(path,doc,link.Token);
    }

    internal async Task ReportPlace(Site fix,string name)
    {
        if (!Online || Session is not string session || link==null) throw new InvalidOperationException(Appearance.Translate("Sign in to Social with beta access first."));
        var p=fix.Position*1000;
        var place=new {ok=1,t=DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),name,sys=fix.SystemId,
            body=fix.Local ? fix.Context:"",pos=new[]{p.X,p.Y,p.Z}};
        await Post("beta/place",new {session,place},link.Token);
    }

    internal async Task RateHelp(string id,string? rating)
    {
        if (rating == null) return;
        if (rating is not ("up" or "down" or "none") || string.IsNullOrEmpty(id))
            throw new InvalidOperationException(Appearance.Translate("Invalid rating."));
        await Call("friends/helped",new {id,how=rating});
    }

    internal Task<JsonElement> Publish() => Call("friends/update",new {name=profile.Name,friends=profile.Friends.Keys,
        named=Friends(),hidden=profile.Hidden,requests=profile.Requests,beacons=Kinds,idle=Away,serverBeacons=false});

    internal Task<JsonElement> AnswerDanger(string rid,bool present) =>
        Call(present ? "danger/yes" : "danger/no",new {id=profile.DangerId,rid});

    internal async Task<JsonElement> Hazards(string? what,string? place,string? shard)
    {
        if(what==null)
        {
            using var response=await http.GetAsync("danger",lifetime.Token);
            response.EnsureSuccessStatusCode();
            return await response.Content.ReadFromJsonAsync<JsonElement>(lifetime.Token);
        }
        if(!Online || string.IsNullOrEmpty(shard)) throw new InvalidOperationException(Appearance.Translate("Connect to Social and a game shard before posting."));
        return await Call("danger",new {id=profile.DangerId,a=place,what,shard,name=profile.Name});
    }

    internal Task<JsonElement> ResolveMarker(string code) => Post("mark/get",new { @short=code },lifetime.Token);

    internal async Task Party(string? join)
    {
        if (!Online || link == null) throw new InvalidOperationException(Appearance.Translate("Connect to Social first."));
        if (PartyCode != null) throw new InvalidOperationException(Appearance.Translate("Leave the current party first."));
        string? code = join?.Trim().Replace("-","").ToUpperInvariant();
        if (code != null && !Regex.IsMatch(code,@"\A[A-Z0-9]{6}\z")) throw new InvalidOperationException(Appearance.Translate("Enter a six-character party code."));
        var ct = link.Token;
        var data = await Post(code == null ? "party" : $"party/{code.Insert(3,"-")}/join",
            new {name=profile.Name,device=profile.Device,state=SharedState},ct);
        ct.ThrowIfCancellationRequested();
        if (!Regex.IsMatch(data.Str("code"),@"\A[A-Z0-9]{3}-?[A-Z0-9]{3}\z") || data.Str("key")=="" || data.Str("id")=="")
            throw new InvalidDataException(Appearance.Translate("Incomplete party response."));
        PartyCode=data.Str("code"); partyKey=data.Str("key"); partyId=data.Str("id");
        party=CancellationTokenSource.CreateLinkedTokenSource(ct);
        _ = Listen($"party/{PartyCode}/events?id={Uri.EscapeDataString(partyId)}&key={Uri.EscapeDataString(partyKey)}",true,party.Token);
    }

    internal async Task PartyAction(string act,string? target=null)
    {
        if (party == null) throw new InvalidOperationException(Appearance.Translate("Join a party first."));
        await Post($"party/{PartyCode}/act",new {id=partyId,key=partyKey,act,target},party.Token);
        if (act is "leave" or "disband") EndParty();
    }
    private void EndParty()
    {
        party?.Cancel(); party?.Dispose(); party=null;
        PartyCode=partyId=partyKey=null;
        Roster=default;
        SharedState = new {};
        Members?.Invoke(default);
    }

    internal void Disconnect()
    {
        EndParty();
        link?.Cancel(); link?.Dispose(); link=null;
        fid=token=Code=null;
    }

    public void Dispose()
    {
        lifetime.Cancel();
        Disconnect();
        lifetime.Dispose();
        http.Dispose();
    }
}
