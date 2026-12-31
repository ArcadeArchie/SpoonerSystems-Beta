using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace SpoonerSystems.Desktop;

// The dashboard's SPOON- format stores metres in signed big-endian fields.
// Surface coordinates are in the rotating body's frame at the encoded second.
internal static class MarkerCode
{
    private static byte Check(ReadOnlySpan<byte> bytes)
    {
        int n=5381;
        foreach (var b in bytes) n=unchecked((n*33)^b);
        return (byte)n;
    }
    private static string Clean(string value,int count) => string.Concat(Regex.Replace(value,
        @"[\s\p{Cc}\p{Cf}]+"," ").Trim().EnumerateRunes().Take(count));
    private static byte[] EncodeText(string text,int count,int budget)
    {
        var result=new List<byte>();
        foreach(var rune in Clean(text,count).EnumerateRunes())
        {
            if(result.Count+rune.Utf8SequenceLength>budget) break;
            result.AddRange(Encoding.UTF8.GetBytes(rune.ToString()));
        }
        return result.ToArray();
    }
    internal static string? Encode(Site site,double now,string title,string note)
    {
        int sys=Array.IndexOf(StarAtlas.Systems,site.SystemId);
        if(sys<0 || site.IsBody) return null;
        var match=Regex.Match(site.Frame,@"^(Stanton|Pyro|Nyx)([1-9])([a-h]?)$");
        if(site.Local && !match.Success) return null;
        var at=(uint)Math.Round(now);
        var pos=site.Local ? site.Position.Turn(StarAtlas.Angle(site.Frame,at)) : site.Position;
        int header=site.Local?21:24;
        var name=EncodeText(title,40,63);
        var text=EncodeText(note,140,314-header-name.Length);
        var data=new byte[header+1+name.Length+text.Length];
        data[0]=(byte)(64 | sys<<4 | (site.Local?int.Parse(match.Groups[2].Value):0));
        data[1]=(byte)(match.Groups[3].Length==0?0:match.Groups[3].Value[0]-'a'+1);
        int index=2, width=site.Local?4:5;
        foreach(var km in new[] {pos.X,pos.Y,pos.Z})
        {
            long metres=(long)Math.Round(km*1000);
            long limit=1L<<(width*8-1);
            if(metres < -limit || metres>=limit) return null;
            for(int j=width-1;j>=0;j--) data[index++]=(byte)(metres>>(j*8));
        }
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(header-7),at);
        data[header-1]=(byte)name.Length;
        name.CopyTo(data,header);
        text.CopyTo(data,header+name.Length);
        data[^1]=Check(data.AsSpan(0,data.Length-1));
        return "SPOON-"+System.Buffers.Text.Base64Url.EncodeToString(data);
    }

    internal static SavedPoint? Decode(string input)
    {
        if(input.Length>4000) return null;
        var match=Regex.Match(input,@"SPOON-([A-Za-z0-9_-]{29,560})(?![A-Za-z0-9_-])");
        if(!match.Success) return null;
        try
        {
            var bytes=System.Buffers.Text.Base64Url.DecodeFromChars(match.Groups[1].Value);
            if(bytes.Length<22 || bytes[^1]!=Check(bytes.AsSpan(0,bytes.Length-1)) || bytes[0]>>6!=1 || bytes[1]>31) return null;
            int planet=bytes[0]&15,moon=bytes[1]&15,sys=(bytes[0]>>4)&3;
            if(sys>=StarAtlas.Systems.Length || moon>8) return null;
            var frame=StarAtlas.Systems[sys];
            int header=planet==0?24:21,width=planet==0?5:4;
            if(bytes.Length<header+1 || header+bytes[header-1]>=bytes.Length) return null;
            if(planet!=0) frame=char.ToUpperInvariant(frame[0])+frame[1..]+planet+(moon==0?"":((char)('a'+moon-1)).ToString());
            int offset=2;
            double[] p=new double[3];
            for(int i=0;i<3;i++)
            {
                long n=(sbyte)bytes[offset++];
                for(int j=1;j<width;j++) n=(n<<8)|bytes[offset++];
                p[i]=n/1000d;
            }
            var distance=new Km(p[0],p[1],p[2]).Length;
            if(planet==0 ? distance>500e6 : !StarAtlas.Index.TryGetValue(frame,out var body) ||
                !body.IsBody || distance<body.Radius*.9 || distance>body.Radius*4) return null;
            var t=BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(header-7));
            if(t<1700000000) return null;
            var utf=new UTF8Encoding(false,true);
            var name=Clean(utf.GetString(bytes,header,bytes[header-1]),40);
            var note=Clean(utf.GetString(bytes.AsSpan((header+bytes[header-1])..^1)),140);
            return new(Guid.NewGuid().ToString("N"),frame,p,t,name==""?"Shared marker":name,note,1);
        }
        catch(Exception e) when (e is FormatException or DecoderFallbackException) { return null; }
    }

    internal static string Sun(Site site,double unix)
    {
        if (!site.Local || !StarAtlas.Index.TryGetValue(site.Frame,out var body)) return "";
        var hours=Spin.Of(body.Id,body.Radius).Hours;
        var sun=(body.Position * -1).Turn(-StarAtlas.Angle(body.Id,unix)).Unit;
        var pos=site.Position.Unit;
        if(hours<=0 || pos.Length==0 || sun.Length==0) return "";
        var day=sun.Dot(pos)>0;
        var hourAngle=Math.Atan2(pos.Y,pos.X)-Math.Atan2(sun.Y,sun.X);
        var angle=-Math.Tan(Math.Asin(pos.Z))*Math.Tan(Math.Asin(sun.Z));
        var label=day?"Daylight":"Night";
        if(Math.Abs(angle)>=1) return label;
        var gap=((day?1:-1)*Math.Acos(angle)-hourAngle+2*Math.Tau)%Math.Tau;
        var minutes=(int)Math.Ceiling(gap/Math.Tau*hours*60);
        return $"{label} · {(day?"sunset":"sunrise")} in {minutes/60}h {minutes%60:00}m";
    }
}
