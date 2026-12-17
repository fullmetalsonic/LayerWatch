using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace LayerWatch;

internal record Pairing(Device? Device,string Code,ServerProfile? Server=null,Guid Profile=default,string Alias="");
internal sealed class Storage(string home)
{
    public static readonly Storage Default=new(Path.Combine(AppContext.BaseDirectory,"Data"));
    public string Home=>home;
    public string Photos=>Path.Combine(home,"Captures");
    public Archive Records {get;}=new(Path.Combine(home,"Captures"));
    public Storage NewDevice()=>new(Path.Combine(Home,"Printers",Guid.NewGuid().ToString("N")));
    public System.Collections.Generic.IEnumerable<Storage> Devices()
    {
        if(Saved)yield return this;
        var root=Path.Combine(Home,"Printers");
        if(!Directory.Exists(root))yield break;
        foreach(var path in Directory.GetDirectories(root).OrderBy(Directory.GetCreationTimeUtc))
        {
            if(!Guid.TryParseExact(Path.GetFileName(path),"N",out _) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))continue;
            var storage=new Storage(path);
            if(storage.Saved)yield return storage;
        }
    }
    string Secret=>Path.Combine(Home,"printer.dpapi");
    string Preferences=>Path.Combine(Home,"settings.json");
    public bool Saved=>File.Exists(Secret);

    public Pairing? Load()
    {
        if(!Saved) return null;
        var encrypted=File.ReadAllBytes(Secret);
        var plain=ProtectedData.Unprotect(encrypted,null,DataProtectionScope.CurrentUser);
        try
        {
            var link=JsonSerializer.Deserialize<Pairing>(plain);
            // Legacy profiles have no local identifier. Reuse the same opaque
            // ID when an encrypted profile is copied to another version.
            return link!=null && link.Profile==default?
                link with {Profile=new Guid(SHA256.HashData(encrypted).AsSpan(0,16))}:link;
        }
        finally {CryptographicOperations.ZeroMemory(plain);}
    }

    public Settings Read()
    {
        if(!File.Exists(Preferences))return new(AutoPause:false);
        var s=JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(Preferences)) ?? new(AutoPause:false);
        return s with {Threshold=Math.Clamp(s.Threshold,50,95),Required=Math.Clamp(s.Required,2,10),
            KeepDays=Math.Clamp(s.KeepDays,1,365),LimitMb=Math.Clamp(s.LimitMb,100,51200)};
    }

    internal static void Replace(string path,byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp=path+".tmp";
        File.WriteAllBytes(temp,data);
        File.Move(temp,path,true);
    }
    public void SaveSettings(Settings settings) => Replace(Preferences,JsonSerializer.SerializeToUtf8Bytes(settings));
    public void Remember(Pairing p) => Replace(Secret,Seal(p));
    internal static byte[] Seal<T>(T p)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(p);
        try { return ProtectedData.Protect(bytes,null,DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    public void Forget() => File.Delete(Secret);

    internal string MobilePath=>Path.Combine(Home,"mobile.dpapi");
    public void SaveMobile(Mobile config)=>Replace(MobilePath,Seal(config));
    public Mobile LoadMobile()
    {
        if(!File.Exists(MobilePath))return new();
        var data=ProtectedData.Unprotect(File.ReadAllBytes(MobilePath),null,DataProtectionScope.CurrentUser);
        try {return JsonSerializer.Deserialize<Mobile>(data)??new();}
        finally {CryptographicOperations.ZeroMemory(data);}
    }
}
