#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <wrl/client.h>
#include <algorithm>
using Microsoft::WRL::ComPtr;
#define CHECK(x) do { HRESULT result=(x); if(FAILED(result))return result; } while(0)

struct Media {
    HRESULT com=CoInitializeEx(nullptr,COINIT_MULTITHREADED);
    HRESULT mf=MFStartup(MF_VERSION);
    ~Media(){if(SUCCEEDED(mf))MFShutdown();if(SUCCEEDED(com))CoUninitialize();}
};
using Fill=int(__stdcall *)(int,BYTE*,int);

static HRESULT VideoType(IMFMediaType* type,GUID subtype,UINT w,UINT h,UINT fps){
    CHECK(type->SetGUID(MF_MT_MAJOR_TYPE,MFMediaType_Video));
    CHECK(type->SetGUID(MF_MT_SUBTYPE,subtype));
    CHECK(type->SetUINT32(MF_MT_INTERLACE_MODE,MFVideoInterlace_Progressive));
    CHECK(MFSetAttributeSize(type,MF_MT_FRAME_SIZE,w,h));
    CHECK(MFSetAttributeRatio(type,MF_MT_FRAME_RATE,fps,1));
    return MFSetAttributeRatio(type,MF_MT_PIXEL_ASPECT_RATIO,1,1);
}

extern "C" __declspec(dllexport) HRESULT __stdcall Encode(const wchar_t* path,int w,int h,int count,int fps,Fill fill){
    if(w<128 || w>1920 || h<128 || h>1920 || (w|h)&1 || count<1 || fps<1 || fps>60)return E_INVALIDARG;
    Media media; CHECK(media.mf);
    ComPtr<IMFSinkWriter> writer;
    ComPtr<IMFMediaType> input,output;
    DWORD stream=0;
    CHECK(MFCreateSinkWriterFromURL(path,nullptr,nullptr,&writer));
    CHECK(MFCreateMediaType(&output));
    CHECK(VideoType(output.Get(),MFVideoFormat_H264,w,h,fps));
    CHECK(output->SetUINT32(MF_MT_AVG_BITRATE,std::clamp(w*h*5,600000,12000000)));
    CHECK(writer->AddStream(output.Get(),&stream));
    CHECK(MFCreateMediaType(&input));
    CHECK(VideoType(input.Get(),MFVideoFormat_RGB32,w,h,fps));
    CHECK(input->SetUINT32(MF_MT_DEFAULT_STRIDE,static_cast<UINT32>(-w*4)));
    CHECK(writer->SetInputMediaType(stream,input.Get(),nullptr));
    CHECK(writer->BeginWriting());
    const DWORD size=w*h*4;
    for(int i=0;i<count;++i){
        ComPtr<IMFMediaBuffer> buffer;
        ComPtr<IMFSample> sample;
        CHECK(MFCreateMemoryBuffer(size,&buffer));
        BYTE* data=nullptr;
        CHECK(buffer->Lock(&data,nullptr,nullptr));
        int ok=fill(i,data,size);
        CHECK(buffer->Unlock());
        if(!ok)return E_FAIL;
        CHECK(buffer->SetCurrentLength(size));
        CHECK(MFCreateSample(&sample));
        CHECK(sample->AddBuffer(buffer.Get()));
        auto t=i*10000000LL/fps;
        CHECK(sample->SetSampleTime(t));
        CHECK(sample->SetSampleDuration((i+1LL)*10000000/fps-t));
        CHECK(writer->WriteSample(stream,sample.Get()));
    }
    return writer->Finalize();
}

// Decode the finished video before removing any source frames. A requested
// still uses the same decoder and presentation timestamps as the verifier.
extern "C" __declspec(dllexport) HRESULT __stdcall ReadMovie(const wchar_t* path,int w,int h,int count,int fps,int index,BYTE* pixels,int capacity){
    if(w<128 || w>1920 || h<128 || h>1920 || count<1 || fps<1 || fps>60 || index>=count ||
       (index>=0 && (!pixels || capacity<w*h*4)))return E_INVALIDARG;
    Media media; CHECK(media.mf);
    ComPtr<IMFSourceReader> reader;
    ComPtr<IMFAttributes> attr;
    CHECK(MFCreateAttributes(&attr,1));
    CHECK(attr->SetUINT32(MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING,TRUE));
    CHECK(MFCreateSourceReaderFromURL(path,attr.Get(),&reader));
    const DWORD video=MF_SOURCE_READER_FIRST_VIDEO_STREAM;
    ComPtr<IMFMediaType> native,type;
    CHECK(reader->GetNativeMediaType(video,0,&native));
    GUID subtype;UINT32 width,height;
    CHECK(native->GetGUID(MF_MT_SUBTYPE,&subtype));
    CHECK(MFGetAttributeSize(native.Get(),MF_MT_FRAME_SIZE,&width,&height));
    if(subtype!=MFVideoFormat_H264 || width!=UINT(w) || height!=UINT(h))return E_FAIL;
    CHECK(MFCreateMediaType(&type));
    CHECK(type->SetGUID(MF_MT_MAJOR_TYPE,MFMediaType_Video));
    CHECK(type->SetGUID(MF_MT_SUBTYPE,index<0?MFVideoFormat_NV12:MFVideoFormat_RGB32));
    CHECK(reader->SetCurrentMediaType(video,nullptr,type.Get()));
    if(index>0){
        PROPVARIANT pos={};pos.vt=VT_I8;pos.hVal.QuadPart=index*10000000LL/fps;
        CHECK(reader->SetCurrentPosition(GUID_NULL,pos));
    }
    int seen=0;
    for(int tries=0;tries<count+1024;++tries){
        DWORD flags=0; LONGLONG stamp=0;
        ComPtr<IMFSample> sample;
        CHECK(reader->ReadSample(video,0,nullptr,&flags,&stamp,&sample));
        if(flags & (MF_SOURCE_READERF_ERROR|MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED))return E_FAIL;
        if(sample){
            ++seen;
            if(index>=0 && (stamp*fps+5000000)/10000000>=index){
                ComPtr<IMFMediaBuffer> buffer;
                CHECK(sample->ConvertToContiguousBuffer(&buffer));
                ComPtr<IMF2DBuffer> rows;
                if(SUCCEEDED(buffer.As(&rows))){
                    BYTE* top;LONG stride;
                    CHECK(rows->Lock2D(&top,&stride));
                    HRESULT hr=MFCopyImage(pixels,w*4,top,stride,w*4,h);
                    rows->Unlock2D();return hr;
                }
                BYTE* bytes;DWORD length;
                CHECK(buffer->Lock(&bytes,nullptr,&length));
                HRESULT hr=E_FAIL;
                if(length>=DWORD(w*h*4))hr=MFCopyImage(pixels,w*4,bytes,w*4,w*4,h);
                buffer->Unlock();return hr;
            }
        }
        if(flags & MF_SOURCE_READERF_ENDOFSTREAM)return index<0 && seen==count?S_OK:E_FAIL;
    }
    return E_FAIL;
}
