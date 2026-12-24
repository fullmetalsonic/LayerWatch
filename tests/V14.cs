using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using LayerWatch;

internal static partial class Program
{
    static void V14()
    {
        foreach(int count in new[]{1,2,3,4,5,6,9,10,16,32})
        foreach(int choice in new[]{0,1,2,3,4})
        foreach(int width in new[]{900,1450})
        {
            var layout=WallLayout.For(count,choice,100,width);
            Check(layout.Page==layout.Pages-1 && layout.Capacity*layout.Pages>=count &&
                layout.Columns*layout.Rows>=count-layout.Page*layout.Capacity &&
                layout.Columns<=(width<970?2:3),"complete adaptive wall");
        }
        Check(WallLayout.For(9,0,0,1080,760).Capacity==6 && WallLayout.For(10,0,0,920,720).Capacity==4,"small monitor automatic pagination");
        var pace=new AnalysisPace();
        pace.Record(70);
        Check(1800<pace.Interval(false) && pace.Interval(true)==1000,"normal and focused cadence");
        for(int i=0;i<8;i++)pace.Record(3800);
        Check(4000==pace.Interval(false) && pace.Interval(true)==2000,"bounded backpressure");
        for(int i=0;i<18;i++)pace.Record(120);
        Check(2000==pace.Interval(false) && pace.Interval(true)==1000,"load recovery");

        var profiles=new Storage(Path.Combine(AppContext.BaseDirectory,"Fixtures",Guid.NewGuid().ToString("N")));
        var extra=profiles.NewDevice();
        var ff=new Device("192.168.1.17","DEMO-A");
        var a=new Pairing(ff,"testonly",null,Guid.NewGuid(),"1호기");
        var api=new ServerProfile(LinkType.Moonraker,"http://printer.local:7125","fake","http://cam.local/image.jpg");
        var b=new Pairing(null,"",api,Guid.NewGuid(),"2호기");
        profiles.Remember(a);extra.Remember(b);
        profiles.SaveSettings(new(AutoPause:false,Threshold:79));
        extra.SaveSettings(new(AutoPause:true,Threshold:92));
        var mobile=new Mobile(true,"999999999:"+new string('b',32),"999999999");
        extra.SaveMobile(mobile);
        var list=profiles.Devices().ToArray();
        Check(list.Length==2 && list[0].Load()==a && list[1].Load()==b,"independent DPAPI profiles and enumeration");
        Check(!profiles.Read().AutoPause && extra.Read().AutoPause && profiles.Read().Threshold==79 && extra.Read().Threshold==92,"settings isolated");
        Check(!profiles.LoadMobile().Telegram && extra.LoadMobile()==mobile,"channels isolated");
        var incident=Incident.Create("fixture",null,DateTimeOffset.Now) with {Profile=b.Profile};
        extra.Records.Add(incident,[23,42],extra.Read());
        Check(profiles.Records.List().Count==0 && extra.Records.List().Single().Profile==b.Profile,"separate records and quotas");
        extra.Forget();
        Check(profiles.Devices().Single().Load()==a && extra.Records.List().Count==1,"forget one profile retains evidence and peers");
        var claims=new Connections();
        var first=new object();var second=new object();
        Check(claims.Acquire(first,ff,null,null) && !claims.Acquire(second,ff with {Address="192.168.1.23"},null,null),"duplicate serial excluded");
        Check(claims.Acquire(second,null,api,null),"independent targets");
        Check(!claims.Acquire(new object(),null,api with {Server="http://PRINTER.local:7125/",Camera="http://other.local/img"},null),"same controller detected even with changed camera");
        Check(!claims.Acquire(new object(),null,new(LinkType.Camera,"","",api.Camera),null),"duplicate video source");
        claims.Release(second);
        Check(claims.Acquire(second,null,api,null),"release after disconnect");
        Console.WriteLine("v1.4: adaptive layouts, analysis scheduling, duplicate targets, storage and channel isolation passed");
    }

    // Local TCP printers use the application's actual transport, decoding,
    // inference, dispatcher and controls. All traffic is confined to loopback.
    sealed class FleetServer:IDisposable
    {
        readonly TcpListener listener=new(IPAddress.Loopback,0);
        readonly CancellationTokenSource stop=new();
        readonly byte[] good,bad;
        public int Requests,Commands;
        public volatile int Failed=-1;
        public volatile int Defect=-1;
        public readonly int[] Reads=new int[12],Photos=new int[12];
        public volatile string? FirstStatus;
        public volatile int FirstProgress=12;
        public readonly int[] Pauses=new int[12];
        public string Base(int i)=>$"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/{i}/";
        public FleetServer(byte[] healthy,byte[] failure)
        {
            good=healthy;bad=failure;listener.Start();_=Task.Run(Listen);
        }
        async Task Listen()
        {
            try
            {
                while(!stop.IsCancellationRequested)
                {
                    var c=await listener.AcceptTcpClientAsync(stop.Token);
                    _=Respond(c);
                }
            }
            catch(Exception) when(stop.IsCancellationRequested){}
        }
        async Task Respond(TcpClient client)
        {
            using var socket=client;
            try
            {
                using var stream=client.GetStream();
                using var reader=new StreamReader(stream,Encoding.ASCII,leaveOpen:true);
                var request=(await reader.ReadLineAsync(stop.Token))!.Split(' ');
                int length=0;
                bool chunks=false;
                while(await reader.ReadLineAsync(stop.Token) is {Length:>0} header)
                {
                    if(header.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase))length=int.Parse(header[15..]);
                    if(header.Contains("chunked",StringComparison.OrdinalIgnoreCase))chunks=true;
                }
                if(length>0)await reader.ReadBlockAsync(new char[length],stop.Token);
                if(chunks)
                {
                    while(Convert.ToInt32(await reader.ReadLineAsync(stop.Token),16) is int size && size>0)
                    {
                        await reader.ReadBlockAsync(new char[size],stop.Token);
                        await reader.ReadLineAsync(stop.Token);
                    }
                    await reader.ReadLineAsync(stop.Token);
                }
                int counter=Interlocked.Increment(ref Requests);
                var path=request[1].Split('?')[0].Split('/');
                int i=int.Parse(path[1]);
                string action=string.Join('/',path.Skip(2));
                bool video=action=="photo";
                bool failed=i==Failed && !video;
                if(request[0]!="GET")
                {
                    Interlocked.Increment(ref Commands);
                    if(action=="api/job" && request[0]=="POST")Interlocked.Increment(ref Pauses[i]);
                }
                if(action=="api/job" && request[0]=="GET")Interlocked.Increment(ref Reads[i]);
                if(video)Interlocked.Increment(ref Photos[i]);
                string state=Pauses[i]>0?"Paused":i==0?FirstStatus??"Printing":"Printing";
                string json=action switch {
                    "api/version"=>"{\"server\":\"2.0\",\"text\":\"OctoPrint 2.0\"}",
                    "api/printer"=>"{\"temperature\":{\"tool0\":{\"actual\":212},\"bed\":{\"actual\":60}}}",
                    "api/job"=>"{\"job\":{\"file\":{\"path\":\"Fixture-"+i+".gcode\"}},\"progress\":{\"completion\":"+(i==0?FirstProgress:12+i*7)+",\"printTime\":240},\"state\":\""+state+"\"}",
                    _=>"{}"};
                byte[] frame=i==Defect?bad:good;
                byte[] payload=video?[255,216,255,254,0,5,(byte)i,(byte)counter,(byte)(counter>>8),..frame.AsSpan(2)]:Encoding.UTF8.GetBytes(json);
                string status=failed?"503 Unavailable":"200 OK";
                string type=video?"image/jpeg":"application/json";
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: {payload.Length}\r\nContent-Type: {type}\r\nConnection: close\r\n\r\n"),stop.Token);
                await stream.WriteAsync(payload,stop.Token);
            }
            catch(Exception ex) when(stop.IsCancellationRequested || ex is IOException or SocketException){}
        }
        public void Dispose(){stop.Cancel();listener.Stop();}
    }

    static void FleetScreens(string comparison,byte[] failure,Action<Window,string> render)
    {
        using var server=new FleetServer(File.ReadAllBytes(comparison),failure);
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var root=new Storage(Path.Combine(AppContext.BaseDirectory,"Fixtures",Guid.NewGuid().ToString("N")));
        var window=new MainWindow();
        window.Width=1120;window.Height=880;
        var views=new List<PrinterView>();
        var timer=Stopwatch.StartNew();
        void Wait(Func<bool> condition,string name,int timeout=18000)
        {
            long start=timer.ElapsedMilliseconds;
            var frame=new DispatcherFrame();
            var poll=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(60)};
            poll.Tick+=(_,_)=>{if(condition() || timer.ElapsedMilliseconds-start>timeout)frame.Continue=false;};
            poll.Start();Dispatcher.PushFrame(frame);poll.Stop();
            Check(condition(),name+" "+string.Join("/",views.Select(v=>v.LinkState.Text+" "+v.WatchState.Text+" "+v.Hint.Text)));
        }
        void Click(Button b)=>b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Add(int i)
        {
            var store=i==0?root:root.NewDevice();
            string url=server.Base(i);
            var link=i==2?new ServerProfile(LinkType.Camera,"","",url+"photo"):
                new ServerProfile(LinkType.OctoPrint,url,"demo",url+"photo");
            store.Remember(new(null,"",link,Guid.NewGuid(),i switch {
                0=>"작업실 · 1호기",1=>"시제품 · 2호기",2=>"상부 카메라",_=>$"프린터 {i+1}"}));
            store.SaveSettings(new(AutoPause:i==0,Clips:false,Timelapse:i==0?new LapseOptions(true,5):null));
            var view=window.AddView(store);
            views.Add(view);
            view.StartSaved(false);
        }
        server.FirstStatus="Operational";
        server.Failed=0;
        Add(0);
        window.ShowDetail(views[0]);
        var first=views[0];
        Wait(()=>first.Retrying,"offline saved printer stays in Auto");
        server.Failed=-1;
        first.RetrySaved();
        Wait(()=>first.Waiting && first.Latest==null,"auto idle status only");
        Check(server.Photos[0]==0 && first.Automatic && first.Armed && first.AutoPause.IsChecked==true,"saved Auto waits without opening camera");
        render(window,"auto-wait");
        server.FirstStatus="Printing";
        Wait(()=>views[0].Last?.Score!=null,"single printer analyses");
        Check(!window.IsWall && window.All.Visibility==Visibility.Collapsed && views[0].Armed,"solo mode");
        render(window,"single");
        server.FirstStatus="Paused";
        Wait(()=>first.Last?.Job?.Paused==true && first.Last.Score==null,"paused suspends AI and never resumes printer");
        server.FirstStatus="Printing";
        Wait(()=>first.Last?.Score!=null,"resume after pause");
        server.FirstProgress=100;
        Wait(()=>first.Last is {Job.Progress:1,Score:not null} && first.Hint.Text.Contains("100%"),"100 percent keeps updating risk while printing");
        Check(first.Mode=="알림 전용" && first.Armed && server.Commands==0 && first.AutoPause.IsChecked==true,
            "early 100 percent preserves settings without sending a command");
        Wait(()=>first.FilmStatus.Text.Contains("촬영 중"),"resume displays active recording at 100 percent");
        render(window,"still-printing-at-100");
        server.FirstStatus="Operational";
        Wait(()=>first.Waiting && first.Latest==null && first.Last?.Score==null,"finished returns to idle");
        server.FirstProgress=12;
        var library=new FilmLibrary(root.Records,root.Read().Film);
        Wait(()=>library.List().Count==1 && library.Pending().Length==0,"auto job closed and verified MP4");
        int photos=server.Photos[0],polls=server.Reads[0];
        Wait(()=>server.Reads[0]>polls,"polls while idle");
        Check(server.Photos[0]==photos && server.Commands==0,"idle camera stopped without controls");
        server.FirstStatus="Printing";
        Wait(()=>first.Last?.Score!=null && !first.Waiting,"new job starts automatically");
        Check(first.Mode=="자동 정지" && !first.Hint.Text.Contains("100%"),"new job restores configured mode");
        Wait(()=>library.Pending().Length==1,"new job opens its own timelapse");
        void Switch(bool on)
        {
            first.AutoWatch.IsChecked=on;
            first.AutoWatch.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        }
        Switch(false);
        Wait(()=>!first.Armed && !first.Busy && first.Latest!=null && first.Last?.Score==null,"switch off while printing");
        Check(!root.Read().AutoStart && root.Read().AutoPause && server.Commands==0,"Auto off independent from auto pause");
        Click(first.Action);
        Wait(()=>first.Armed && first.Last?.Score!=null,"one manual job");
        server.FirstStatus="Operational";
        Wait(()=>!first.Armed && first.Options.IsEnabled,"manual ends on completion");
        server.FirstStatus="Printing";
        Wait(()=>first.Last?.Job?.Running==true,"preview sees next print");
        Check(!first.Armed && first.Last?.Score==null,"manual stays off for following job");
        Switch(true);
        Wait(()=>first.Armed && first.Last?.Score!=null,"switch on during an existing print");
        Check(root.Read().AutoStart && server.Commands==0,"toggle persisted and never controls printer");
        server.FirstStatus=null;
        Add(1);
        window.ShowWall();
        Wait(()=>views[1].Last?.Score!=null,"dual camera stream");
        Check(window.IsWall && window.Wall.Children.Count==2 && window.Wall.Columns==2,"auto 2");
        render(window,"two");
        Click(views[1].Tile.Toggle);
        Wait(()=>!views[1].Busy && !views[1].Armed && views[1].Latest!=null,"single remaining");
        Check(window.Selected==views[0] && !window.IsWall && views[0].Armed,"return to single when one monitoring");
        window.Selector.SelectedIndex=1;
        Click(views[1].Action);
        Wait(()=>views[1].Armed && window.IsWall,"automatic overview after arming a second device");
        for(int i=2;i<4;i++)Add(i);
        window.ShowWall();
        Wait(()=>views.All(v=>v.Last?.Score!=null),"4 concurrent real inference paths");
        Check(!views[2].AutoPause.IsEnabled && views[2].Last!.Job!.CameraOnly && views[0].AutoPause.IsChecked==true,"mixed camera and controller isolation");
        Check(!views[2].AutoWatch.IsEnabled && !views[2].Automatic,"camera alone cannot arm Auto");
        render(window,"four");
        Click(views[1].Tile.FocusCard);
        Check(window.Selected==views[1] && !window.IsWall,"click through to details");
        window.Selector.SelectedIndex=2;
        Check(window.Selected==views[2] && views.All(v=>v.Armed),"quick switch preserves armed states");
        render(window,"detail");
        Click(window.All);
        Check(window.IsWall && views.All(v=>v.Armed),"return to overview");
        Click(views[1].Tile.Toggle);
        Wait(()=>!views[1].Busy && !views[1].Armed && views[1].Latest!=null,"one camera preview");
        Check(views[0].Armed && views[2].Armed && views[3].Armed,"stop one monitor only");
        Click(views[1].Tile.Toggle);
        Wait(()=>views[1].Armed && views[1].Last?.Analysis!=null,"restore monitor");
        server.Failed=3;
        Wait(()=>views[3].Last?.Stale==true,"one offline");
        Check(views[0].Armed && views[1].Last?.Stale==false,"unaffected peer");
        render(window,"offline");
        server.Failed=-1;
        Wait(()=>views[3].Last is {Stale:false,Score:not null},"independent recovery");
        for(int i=4;i<6;i++)Add(i);
        window.ShowWall();
        Wait(()=>views.All(v=>v.Last?.Score!=null),"six live");
        render(window,"six");
        for(int i=6;i<10;i++)Add(i);
        window.ShowWall();
        Wait(()=>views.All(v=>v.Last?.Score!=null),"10 independent analyses",32000);
        Check(window.Wall.Children.Count==9 && window.Next.IsEnabled,"nine plus pagination");
        render(window,"nine");
        window.Width=902;window.Height=640;window.PlaceTiles();
        Check(window.Wall.Columns==2,"narrow window reflow");
        render(window,"narrow");
        window.Width=1120;window.Height=880;
        Click(window.Next);
        Check(window.Wall.Children.Count==1 && window.Wall.Children[0]==views[9].Tile,"second page");
        int prev=server.Reads[0];
        Wait(()=>server.Reads[0]>prev,"offscreen printer polling");
        Check(views.All(v=>v.Armed) && server.Commands==0,"page changes never control printers");
        server.Defect=0;
        Wait(()=>server.Pauses[0]==1 && views[0].Unread,"hidden device defect and verified pause",22000);
        Check(server.Commands==1 && views.Skip(1).All(v=>v.Armed && !v.Unread),"one isolated control on mock printer");
        Check(views[0].Store.Records.List().Count==1 && views.Skip(1).All(v=>v.Store.Records.List().Count==0),"isolated evidence");
        Click(window.Attention);
        Check(window.Selected==views[0] && !views[0].Unread,"jump directly to affected device");
        Click(window.All);
        window.LayoutChoice.SelectedIndex=1;
        Check(window.Wall.Children.Count==2 && window.Next.IsEnabled,"manual split");
        var cleanup=Task.WhenAll(views.Skip(1).Select(v=>v.Shutdown()));
        Wait(()=>cleanup.IsCompletedSuccessfully,"background shutdown");
        foreach(var v in views.Skip(1))window.RemoveView(v).GetAwaiter().GetResult();
        Check(window.Selected==views[0] && !window.IsWall && window.All.Visibility==Visibility.Collapsed,"auto return to single");
        var finish=views[0].Shutdown();
        Wait(()=>finish.IsCompletedSuccessfully,"last view shutdown");
        Check(server.Commands==1,"never press resume or toggle");
        Console.WriteLine("v1.4 WPF: 10 simultaneous loopback devices, 2/4/6/9 and paging, stale recovery, one simulated pause only. "+server.Requests+" requests.");
    }
}
