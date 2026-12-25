#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <mfapi.h>
#include <d3d11_4.h>
#include <dxgi1_4.h>
#pragma comment(lib,"d3d11.lib")
#pragma comment(lib,"dxgi.lib")
#include <mfidl.h>
#include <mferror.h>
#include <mftransform.h>
#include <wmcodecdsp.h>
#include <codecapi.h>
#include <wrl/client.h>
#include <algorithm>
#include <cstring>
#include <new>
using Microsoft::WRL::ComPtr;
#define TRY(call) do {HRESULT hr_=(call);if(FAILED(hr_))return hr_;}while(0)
#define API extern "C" __declspec(dllexport)
struct Apartment {
    HRESULT status=CoInitializeEx(nullptr,COINIT_MULTITHREADED);
    ~Apartment(){if(SUCCEEDED(status))CoUninitialize();}
};
struct Lock {
    IMFMediaBuffer* buffer;
    BYTE* ptr=nullptr;
    Lock(IMFMediaBuffer* b):buffer(b){}
    ~Lock(){if(ptr)buffer->Unlock();}
};
// Independent pairs of NV12 rows. Keep small frames on the caller.
template<typename F> static void bands(int w,int h,F fn){
    if(w*h<1000000){fn(0,h);return;}
    struct Job {
        F& run;
        int height;
        volatile LONG next=0;
        void operator()(){
            for(;;){
                int start=(InterlockedIncrement(&next)-1)*64;
                if(start>=height)return;
                run(start,std::min(height,start+64));
            }
        }
        static void CALLBACK work(PTP_CALLBACK_INSTANCE,void* context,PTP_WORK){
            (*static_cast<Job*>(context))();
        }
    } job{fn,h};
    auto work=CreateThreadpoolWork(Job::work,&job,nullptr);
    if(!work){fn(0,h);return;}
    for(int i=0;i<3;i++)SubmitThreadpoolWork(work);
    job();
    WaitForThreadpoolWorkCallbacks(work,TRUE);
    CloseThreadpoolWork(work);
}
static void convert(const BYTE* rgb,int stride,BYTE* y,int w,int h,int pitch,int rows){
    bands(w,h,[=](int begin,int end){

    for(int j=begin;j<end;j+=2){
        auto src=rgb+j*stride;
        auto dst=y+j*pitch;
        auto uv=y+pitch*(rows+j/2);
        for(int i=0;i<w;i+=2,src+=8){
            int r=0,g=0,b=0;
            for(int row=0;row<2;row++){
                auto p=src+row*stride;
                auto out=dst+i+row*pitch;
                out[0]=((66*p[2]+129*p[1]+25*p[0]+128)>>8)+16;
                out[1]=((66*p[6]+129*p[5]+25*p[4]+128)>>8)+16;
                b+=p[0]+p[4];g+=p[1]+p[5];r+=p[2]+p[6];
            }
            *uv++=((-38*r-74*g+112*b+512)>>10)+128;
            *uv++=((112*r-94*g-18*b+512)>>10)+128;
        }
    }
    });
}
static BYTE clamp8(int n){return (BYTE)std::clamp(n>>8,0,255);}
static void unpack(const BYTE* src,int pitch,int rows,BYTE* dest,int stride,int w,int h){
    bands(w,h,[=](int begin,int end){
    for(int j=begin;j<end;j++){
        auto y=src+pitch*j;
        auto uv=src+pitch*(rows+j/2);
        auto d=dest+j*stride;
        for(int i=0;i<w;i+=2){
            int u=uv[i]-128,v=uv[i+1]-128;
            for(int k=0;k<2;k++){
                int a=298*(y[i+k]-16)+128;
                *d++=clamp8(a+516*u);
                *d++=clamp8(a-100*u-208*v);
                *d++=clamp8(a+409*v);
                *d++=255;
            }
        }
    }
    });
}
#include "nv.h"
#include "quick.h"
#include "desktop.h"
#include "amd.h"
struct Codec {
    ComPtr<IMFTransform> m;
    NvEncoder nv;
    Quick quick;
    AmdTransform amd;
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<IMFDXGIDeviceManager> manager;
    ComPtr<ID3D11Texture2D> staging;
    HRESULT decodeDevice(){
        TRY(D3D11CreateDevice(nullptr,D3D_DRIVER_TYPE_HARDWARE,nullptr,D3D11_CREATE_DEVICE_VIDEO_SUPPORT,
            nullptr,0,D3D11_SDK_VERSION,&device,nullptr,&context));
        ComPtr<ID3D11Multithread> sync;
        TRY(device.As(&sync));
        sync->SetMultithreadProtected(TRUE);
        UINT token;
        TRY(MFCreateDXGIDeviceManager(&token,&manager));
        TRY(manager->ResetDevice(device.Get(),token));
        return m->ProcessMessage(MFT_MESSAGE_SET_D3D_MANAGER,(ULONG_PTR)manager.Get());
    }
    HRESULT readSurface(IMFSample* sample,BYTE* pixels,int stride){
        ComPtr<IMFMediaBuffer> buffer;
        TRY(sample->GetBufferByIndex(0,&buffer));
        ComPtr<IMFDXGIBuffer> dx;
        TRY(buffer.As(&dx));
        ComPtr<ID3D11Texture2D> tex;
        TRY(dx->GetResource(IID_PPV_ARGS(&tex)));
        UINT index;
        TRY(dx->GetSubresourceIndex(&index));
        D3D11_TEXTURE2D_DESC d;
        tex->GetDesc(&d);
        if(d.Format!=DXGI_FORMAT_NV12||d.Width<(UINT)w||d.Height<(UINT)h||d.Width>2688||d.Height>2688)return E_FAIL;
        if(staging){
            D3D11_TEXTURE2D_DESC old;staging->GetDesc(&old);
            if(old.Width!=d.Width||old.Height!=d.Height)staging.Reset();
        }
        if(!staging){
            d.ArraySize=1;d.Usage=D3D11_USAGE_STAGING;d.CPUAccessFlags=D3D11_CPU_ACCESS_READ;d.BindFlags=d.MiscFlags=0;
            TRY(device->CreateTexture2D(&d,nullptr,&staging));
        }
        context->CopySubresourceRegion(staging.Get(),0,0,0,0,tex.Get(),index,nullptr);
        D3D11_MAPPED_SUBRESOURCE map;
        TRY(context->Map(staging.Get(),0,D3D11_MAP_READ,0,&map));
        unpack((BYTE*)map.pData,map.RowPitch,d.Height,pixels,stride,w,h);
        context->Unmap(staging.Get(),0);
        return S_OK;
    }
    bool encoder;
    int w,h,fps,pitch,rows;
    LONGLONG index=0;
    HRESULT decodedType(){
        for(DWORD i=0;;i++){
            ComPtr<IMFMediaType> type;
            TRY(m->GetOutputAvailableType(0,i,&type));
            GUID subtype;
            TRY(type->GetGUID(MF_MT_SUBTYPE,&subtype));
            if(subtype!=MFVideoFormat_NV12)continue;
            UINT32 x,y;
            TRY(MFGetAttributeSize(type.Get(),MF_MT_FRAME_SIZE,&x,&y));
            if(x<(UINT)w||x>(UINT)w+31||y<(UINT)h||y>(UINT)h+31)return MF_E_INVALIDMEDIATYPE;
            pitch=MFGetAttributeUINT32(type.Get(),MF_MT_DEFAULT_STRIDE,x);rows=y;
            if(pitch<w||pitch>16384)return MF_E_INVALIDMEDIATYPE;
            return m->SetOutputType(0,type.Get(),0);
        }
    }
    HRESULT init(int enc,int width,int height,int rate,int bits){
        static HRESULT startup=MFStartup(MF_VERSION,MFSTARTUP_LITE);
        TRY(startup);
        encoder=enc>0;w=width;h=height;fps=rate;
        if(w<32||w>2560||h<32||h>2560||(w&1)||(h&1)||fps<1||fps>60||std::min(w,h)>1440)return E_INVALIDARG;
        if(enc==3)return quick.init(w,h,fps,bits);
        if(enc==2)return nv.init(w,h,fps,bits);
        else if(enc==4){TRY(amd.open(m));}
        else TRY(CoCreateInstance(encoder?CLSID_CMSH264EncoderMFT:CLSID_CMSH264DecoderMFT,nullptr,CLSCTX_INPROC_SERVER,IID_PPV_ARGS(&m)));
        if(enc==-1){TRY(decodeDevice());}
        ComPtr<IMFAttributes> attrs;
        if(SUCCEEDED(m->GetAttributes(&attrs)))attrs->SetUINT32(MF_LOW_LATENCY,TRUE);
        ComPtr<ICodecAPI> settings;
        if(SUCCEEDED(m.As(&settings))){
            auto set=[&](const GUID& key,unsigned n,bool flag=false){
                VARIANT value{}; value.vt=flag?VT_BOOL:VT_UI4;
                if(flag)value.boolVal=n?VARIANT_TRUE:VARIANT_FALSE;else value.ulVal=n;
                settings->SetValue(&key,&value);
            };
            set(CODECAPI_AVLowLatencyMode,1,true);
            if(enc==1){
                set(CODECAPI_AVEncCommonRealTime,1,true);
                set(CODECAPI_AVEncCommonQualityVsSpeed,10);
                set(CODECAPI_AVEncMPVDefaultBPictureCount,0);
                set(CODECAPI_AVEncMPVGOPSize,2*rate);
                set(CODECAPI_AVEncNumWorkerThreads,4);
            }
        }
        ComPtr<IMFMediaType> t;
        TRY(MFCreateMediaType(&t));
        TRY(t->SetGUID(MF_MT_MAJOR_TYPE,MFMediaType_Video));
        TRY(t->SetGUID(MF_MT_SUBTYPE,MFVideoFormat_H264));
        TRY(MFSetAttributeSize(t.Get(),MF_MT_FRAME_SIZE,w,h));
        TRY(MFSetAttributeRatio(t.Get(),MF_MT_FRAME_RATE,fps,1));
        TRY(MFSetAttributeRatio(t.Get(),MF_MT_PIXEL_ASPECT_RATIO,1,1));
        TRY(t->SetUINT32(MF_MT_INTERLACE_MODE,MFVideoInterlace_Progressive));
        if(encoder){
            TRY(t->SetUINT32(MF_MT_AVG_BITRATE,bits));
            TRY(t->SetUINT32(MF_MT_MPEG2_PROFILE,eAVEncH264VProfile_Base));
            TRY(m->SetOutputType(0,t.Get(),0));
            ComPtr<IMFMediaType> raw;
            TRY(MFCreateMediaType(&raw));
            TRY(t->CopyAllItems(raw.Get()));
            t=raw;
            TRY(t->SetGUID(MF_MT_SUBTYPE,MFVideoFormat_NV12));
            t->DeleteItem(MF_MT_MPEG2_PROFILE);t->DeleteItem(MF_MT_AVG_BITRATE);
            TRY(t->SetUINT32(MF_MT_DEFAULT_STRIDE,w));
            TRY(m->SetInputType(0,t.Get(),0));
        }else{
            TRY(m->SetInputType(0,t.Get(),0));
            TRY(decodedType());
        }
        TRY(m->ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING,0));
        return m->ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM,0);
    }
    HRESULT process(BYTE* pixels,int stride,BYTE* bytes,int count,int* result){
        if(!pixels||!bytes||!result||count<=0||stride<w*4)return E_INVALIDARG;
        *result=0;
        if(quick.session)return quick.encode(pixels,stride,bytes,count,result);
        if(nv.session)return nv.encode(pixels,stride,bytes,count,result);
        int n=encoder?w*h*3/2:count;
        ComPtr<IMFSample> input;
        ComPtr<IMFMediaBuffer> buffer;
        TRY(MFCreateSample(&input));
        TRY(MFCreateMemoryBuffer(n,&buffer));
        {
            Lock lock(buffer.Get());TRY(buffer->Lock(&lock.ptr,nullptr,nullptr));
            if(encoder)convert(pixels,stride,lock.ptr,w,h,w,h);else memcpy(lock.ptr,bytes,n);
        }
        TRY(buffer->SetCurrentLength(n));
        TRY(input->AddBuffer(buffer.Get()));
        input->SetSampleDuration(10000000LL/fps);
        input->SetSampleTime((index++*10000000LL)/fps);
        if(amd.events){TRY(amd.wait(METransformNeedInput));}
        TRY(m->ProcessInput(0,input.Get(),0));
        if(amd.events){TRY(amd.wait(METransformHaveOutput));}
        for(int round=0;round<3;round++){
            MFT_OUTPUT_STREAM_INFO info{};
            TRY(m->GetOutputStreamInfo(0,&info));
            MFT_OUTPUT_DATA_BUFFER out{};
            ComPtr<IMFSample> sample;
            if(!(info.dwFlags&MFT_OUTPUT_STREAM_PROVIDES_SAMPLES)){
                ComPtr<IMFMediaBuffer> dest;
                if(info.cbSize>128*1024*1024)return E_FAIL;
                TRY(MFCreateMemoryBuffer(std::max(info.cbSize, (DWORD)(encoder?count:pitch*rows*3/2)),&dest));
                TRY(MFCreateSample(&sample));TRY(sample->AddBuffer(dest.Get()));
                out.pSample=sample.Get();
            }
            DWORD status=0;
            HRESULT hr=m->ProcessOutput(0,1,&out,&status);
            if(out.pEvents)out.pEvents->Release();
            if(!sample && out.pSample)sample.Attach(out.pSample);
            if(hr==MF_E_TRANSFORM_NEED_MORE_INPUT)return S_OK;
            if(!encoder && hr==MF_E_TRANSFORM_STREAM_CHANGE){TRY(decodedType());continue;}
            TRY(hr);if(!sample)return E_FAIL;
            if(manager){TRY(readSurface(sample.Get(),pixels,stride));*result=1;return S_OK;}
            ComPtr<IMFMediaBuffer> data;
            TRY(sample->ConvertToContiguousBuffer(&data));
            Lock lock(data.Get());DWORD len;
            TRY(data->Lock(&lock.ptr,nullptr,&len));
            if(encoder){
                if(len>(DWORD)count)return E_FAIL;
                memcpy(bytes,lock.ptr,len);*result=len;
            }else{
                if(len<(DWORD)(pitch*(rows+h/2)))return E_FAIL;
                unpack(lock.ptr,pitch,rows,pixels,stride,w,h);*result=1;
            }
            return S_OK;
        }
        return E_FAIL;
    }
};
API HRESULT CreateVideo(int enc,int w,int h,int rate,int bits,Codec** handle){
    Apartment apartment;
    auto p=new(std::nothrow)Codec{};
    if(!p)return E_OUTOFMEMORY;
    auto hr=p->init(enc,w,h,rate,bits);
    if(FAILED(hr))delete p;else *handle=p;
    return hr;
}
API HRESULT VideoFrame(Codec* p,BYTE* rgb,int stride,BYTE* b,int n,int* result){
    Apartment apartment;
    return p->process(rgb,stride,b,n,result);
}
API HRESULT SetVideoRate(Codec* p,UINT bits){
    Apartment apartment;
    if(!p||!p->encoder||bits<200000||bits>32000000)return E_INVALIDARG;
    if(p->quick.session)return p->quick.tune(bits);
    if(p->nv.session){
        auto& nv=p->nv;
        NV_ENC_RECONFIGURE_PARAMS update{};
        update.version=NV_ENC_RECONFIGURE_PARAMS_VER;
        update.reInitEncodeParams=nv.options;
        nv.config.rcParams.averageBitRate=bits;
        return nv.api.nvEncReconfigureEncoder(nv.session,&update)==NV_ENC_SUCCESS?S_OK:E_FAIL;
    }
    ComPtr<ICodecAPI> settings;
    TRY(p->m.As(&settings));
    VARIANT rate{};
    rate.vt=VT_UI4;rate.ulVal=bits;
    return settings->SetValue(&CODECAPI_AVEncCommonMeanBitRate,&rate);
}
API void FreeVideo(Codec* p){Apartment apartment;delete p;}
