using System;
using System.IO;
namespace LayerWatch;

internal record LapseOptions(bool Enabled=false,int Interval=10,int Fps=30,int Days=30,int LimitGB=10,
    int TrainingMB=1024,bool Samples=true,string Destination="",Guid Key=default)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public Settings Quota=>new(KeepDays:Days,LimitMb:TrainingMB);
    public string Folder(Archive archive)
    {
        if(Destination=="")return Path.Combine(Path.GetDirectoryName(archive.Folder)!,"Timelapse");
        if(Key==Guid.Empty || !Path.IsPathFullyQualified(Destination) || Destination.StartsWith(@"\\") ||
            new DriveInfo(Path.GetPathRoot(Destination)!).DriveType is not (DriveType.Fixed or DriveType.Removable) ||
            !Directory.Exists(Destination))throw new IOException("저장 위치를 확인하세요.");
        return Path.Combine(Destination,"LayerWatch-"+Key.ToString("N")[..12]);
    }
    public bool Valid=>Interval is 0 or 5 or 10 or 30 or 60 && Fps is 15 or 24 or 30 or 60 &&
        Days is >=1 and <=365 && LimitGB is >=1 and <=1024 && TrainingMB is >=100 and <=51200;
}
