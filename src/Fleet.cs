using System;
using System.Collections.Generic;
using System.Linq;

namespace LayerWatch;

internal readonly record struct WallLayout(int Columns,int Rows,int Capacity,int Page,int Pages)
{
    public static WallLayout For(int count,int selected,int page,double width,double height=900)
    {
        int size=selected switch {1=>2,2=>4,3=>6,4=>9,_=>count<=2?2:count<=4?4:count<=6?6:9};
        if(selected==0 && size>4)
            size=width<970?4:height<830?6:size;
        int pages=Math.Max(1,(count+size-1)/size);
        page=Math.Clamp(page,0,pages-1);
        int cards=Math.Max(1,Math.Min(size,count-page*size));
        int columns=Math.Min(cards,size>=6 && width>=970?3:2);
        return new(columns,(cards+columns-1)/columns,size,page,pages);
    }
}

// Only the UI dispatcher acquires or releases claims. Every view owns its
// printer instance until its camera and control tasks have both ended.
internal sealed class Connections
{
    readonly Dictionary<object,HashSet<string>> active=new();
    public bool Acquire(object owner,Device? device,ServerProfile? server,NetworkPrinter? printer)
    {
        HashSet<string> keys=[];
        void Add(string category,Uri uri)
        {
            keys.Add(category+uri.AbsoluteUri);
            if(printer?.ConnectedIP(uri.Host) is {} ip)
                keys.Add(category+new UriBuilder(uri){Host=ip}.Uri.AbsoluteUri);
        }
        if(device!=null)
        {
            keys.Add("serial="+device.Serial);
            keys.Add("flash="+device.Address);
            Add("camera=",new Uri($"http://{device.Address}:8080/?action=stream"));
        }
        else if(server!=null)
        {
            if(server.Endpoint is {} root)Add("server=",root);
            Add("camera=",server.Video);
        }
        else return false;
        if(active.Values.Any(v=>v.Overlaps(keys)))return false;
        active.Add(owner,keys);
        return true;
    }
    public void Release(object owner)=>active.Remove(owner);
}
