using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace LayerWatch;
public partial class Records:Window
{
    readonly Archive store;
    readonly RepeatProtection? protection;
    readonly DispatcherTimer timer=new();
    readonly List<byte[]> video=[];
    public Records():this(Archive.Local){}
    internal Records(Archive archive,RepeatProtection? grace=null)
    {
        store=archive;protection=grace;
        InitializeComponent();
        if(Path.GetFileName(archive.Folder)=="Training")Caption.Text="학습 자료";
        Height=Math.Min(Height,SystemParameters.WorkArea.Height-10);
        TagList.ItemsSource=Archive.Tags.Select(tag=>tag==""?"미분류 · 자동 정리 대상":tag);
        timer.Tick+=(_,_)=>{if(Seek.Value>=Seek.Maximum)Pause();else Seek.Value++;};
        Closed+=(_,_)=>Pause();
        Reload(protection?.PendingId);
    }
    void Pause(){timer.Stop();Play.Content="영상 재생";}
    void Reload(string? select=null)
    {
        try
        {
            var list=store.List();
            Summary.Text=$"전체 {list.Count}건   ·   {list.Sum(store.Bytes)/1048576d:0.#} MB";
            ItemsList.ItemsSource=list;
            ItemsList.SelectedItem=list.FirstOrDefault(i=>i.Id==select)??list.FirstOrDefault();
            if(list.Count==0)ShowItem(null);
        }
        catch {Info.Text="감지 기록을 읽을 수 없습니다.";}
    }
    void RefreshClick(object sender,RoutedEventArgs e)=>Reload((ItemsList.SelectedItem as Incident)?.Id);
    void SelectItem(object sender,SelectionChangedEventArgs e)=>ShowItem(ItemsList.SelectedItem as Incident);
    void ShowItem(Incident? item)
    {
        Pause();video.Clear();Seek.Value=0;Still.Source=null;Length.Text="";
        Rating.IsEnabled=item!=null;
        Play.IsEnabled=Seek.IsEnabled=false;
        Empty.Visibility=item==null?Visibility.Visible:Visibility.Collapsed;
        Result.Text=item?.Result??"";
        Scores.Text=item?.Scores is {} r?(r.Reason==null?$"종합 {r.Risk:P0}":$"{r.Reason}   ·   최고 {r.Risk:P0}")+"   ·   "+r.Detail+"  "+r.Signals:"";
        Info.Text="";
        if(item==null)return;
        TagList.SelectedIndex=Array.IndexOf(Archive.Tags,item.Label);
        if(item.Id==protection?.PendingId)Info.Text=protection.Marked?"오탐 등록 완료 · 직접 재개하면 같은 장면의 재정지를 60초 유예합니다.":"현재 정지된 작업입니다. 정상이면 ‘정상 · 오탐’을 저장한 다음 직접 재개하세요.";
        try
        {
            var image=store.PathOf(item,".jpg");
            if(new FileInfo(image).Length>2_000_000)throw new InvalidDataException();
            Still.Source=Frame.Decode(File.ReadAllBytes(image));
            string clip=store.PathOf(item,".avi");
            if(!File.Exists(clip)){Length.Text="사진만";return;}
            if(new FileInfo(clip).Length>36*1024*1024)throw new InvalidDataException();
            ReadClip(File.ReadAllBytes(clip));
            Seek.Maximum=video.Count-1;
            Play.IsEnabled=Seek.IsEnabled=true;
            Length.Text=$"{(video.Count-1)*timer.Interval.TotalSeconds:0.#}초";
        }
        catch {Info.Text="기록이 정리되었거나 파일을 읽을 수 없습니다. 새로고침해 주세요.";}
    }
    // Only read the bounded MJPEG stream produced by this application.
    internal void ReadClip(ReadOnlySpan<byte> bytes)
    {
        int main=bytes.IndexOf("avih"u8),pos=bytes.IndexOf("movi"u8);
        if(main<0 || pos<0 || !bytes.StartsWith("RIFF"u8))throw new InvalidDataException();
        int us=BinaryPrimitives.ReadInt32LittleEndian(bytes[(main+8)..]);
        timer.Interval=TimeSpan.FromMilliseconds(Math.Clamp(us/1000d,40,2000));
        pos+=4;
        while(pos+8<=bytes.Length && bytes[pos..].StartsWith("00dc"u8))
        {
            int n=BinaryPrimitives.ReadInt32LittleEndian(bytes[(pos+4)..]);
            if(n is <4 or >2000000 || video.Count>=256)throw new InvalidDataException();
            video.Add(bytes.Slice(pos+8,n).ToArray());
            pos+=8+n+(n&1);
        }
        if(video.Count<2)throw new InvalidDataException();
    }
    void ShowFrame()
    {
        if(video.Count==0)return;
        try
        {
            int index=(int)Seek.Value;
            Still.Source=Frame.Decode(video[index]);
            Length.Text=$"{index*timer.Interval.TotalSeconds:0.#} / {(video.Count-1)*timer.Interval.TotalSeconds:0.#}초";
        }
        catch {Pause();Info.Text="영상 프레임을 읽을 수 없습니다.";}
    }
    void SeekVideo(object sender,RoutedPropertyChangedEventArgs<double> e)=>ShowFrame();
    void PlayVideo(object sender,RoutedEventArgs e)
    {
        if(timer.IsEnabled){Pause();return;}
        if(Seek.Value>=Seek.Maximum)Seek.Value=0;
        ShowFrame();timer.Start();Play.Content="일시정지";
    }
    void SaveLabel(object sender,RoutedEventArgs e)
    {
        if(ItemsList.SelectedItem is not Incident item || TagList.SelectedIndex<0)return;
        try
        {
            var label=Archive.Tags[TagList.SelectedIndex];
            store.Label(item,label);
            bool feedback=protection?.Mark(item.Id,Archive.IsNormal(label))==true;
            Reload(item.Id);
            if(feedback && Archive.IsNormal(label))
            {
                Info.Text="오탐 등록 완료 · 직접 재개하면 같은 장면의 재정지를 60초 유예합니다.";
                return;
            }
            if(feedback){Info.Text="분류를 변경하고 오탐 유예를 해제했습니다.";return;}
            Info.Text=label==""?"보호 해제 · 다음 자동 정리 대상입니다.":"이 기기의 사례 학습에 반영합니다. 분류한 기록은 자동 삭제되지 않습니다.";
        }
        catch {Info.Text="분류를 저장할 수 없습니다. 파일과 폴더 권한을 확인하세요.";}
    }
    void Folder(object sender,RoutedEventArgs e)
    {
        try {Directory.CreateDirectory(store.Folder);Process.Start(new ProcessStartInfo(store.Folder){UseShellExecute=true});}
        catch {Info.Text="폴더를 열 수 없습니다.";}
    }
    void Export(object sender,RoutedEventArgs e)
    {
        var dialog=new SaveFileDialog{FileName=$"LayerWatch_labels_{DateTime.Now:yyyyMMdd_HHmmss}.zip",Filter="ZIP 파일|*.zip"};
        if(dialog.ShowDialog(this)!=true)return;
        try
        {
            if(File.Exists(dialog.FileName)){Info.Text="기존 파일을 보호하려면 다른 파일 이름을 사용하세요.";return;}
            int count=store.Export(dialog.FileName);
            Info.Text=count==0?"분류한 사진이 없습니다. 먼저 실제 상태를 저장하세요.":$"학습용 사진과 분류 정보 {count}건을 내보냈습니다.";
        }
        catch {Info.Text="내보내기를 완료하지 못했습니다. 저장 위치를 확인하세요.";}
    }
}
