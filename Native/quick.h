#include "mfx/mfxvideo.h"
#include <memory>
struct Quick {
    mfxSession session=nullptr;
    mfxVideoParam params{};
    mfxFrameSurface1 frame{};
    std::unique_ptr<BYTE[]> surface;
    decltype(&MFXVideoENCODE_EncodeFrameAsync) encodeFrame=nullptr;
    decltype(&MFXVideoCORE_SyncOperation) sync=nullptr;
    decltype(&MFXVideoENCODE_Reset) reset=nullptr;
    decltype(&MFXClose) close=nullptr;
    decltype(&MFXVideoENCODE_Close) stop=nullptr;
    ~Quick(){if(session){stop(session);close(session);}}
    HRESULT init(int w,int h,int rate,int bits){
        static auto lib=LoadLibraryExW(L"libmfxhw64.dll",nullptr,LOAD_LIBRARY_SEARCH_SYSTEM32);
        if(!lib)return E_NOINTERFACE;
        #define MFXGET(var,fn) var=reinterpret_cast<decltype(&fn)>(GetProcAddress(lib,#fn));if(!var)return E_NOINTERFACE
        decltype(&MFXInit) start;MFXGET(start,MFXInit);
        decltype(&MFXVideoENCODE_Init) setup;MFXGET(setup,MFXVideoENCODE_Init);
        MFXGET(encodeFrame,MFXVideoENCODE_EncodeFrameAsync);
        MFXGET(sync,MFXVideoCORE_SyncOperation);
        MFXGET(reset,MFXVideoENCODE_Reset);
        MFXGET(stop,MFXVideoENCODE_Close);
        MFXGET(close,MFXClose);
        #undef MFXGET
        mfxVersion version{};version.Major=1;version.Minor=11;
        if(start(MFX_IMPL_HARDWARE|MFX_IMPL_VIA_D3D11,&version,&session)<0)return E_FAIL;
        auto& c=params.mfx;
        c.CodecId=MFX_CODEC_AVC;c.TargetUsage=MFX_TARGETUSAGE_BEST_SPEED;
        c.TargetKbps=bits/1000;c.RateControlMethod=MFX_RATECONTROL_CBR;
        // Keep the required output buffer below the transport packet limit at high bitrates.
        c.BufferSizeInKB=(mfxU16)std::max(128,bits/16000);
        c.InitialDelayInKB=c.BufferSizeInKB/2;
        c.GopRefDist=1;c.GopPicSize=rate*2;c.IdrInterval=0;
        auto& f=c.FrameInfo;
        f.FourCC=MFX_FOURCC_NV12;f.ChromaFormat=MFX_CHROMAFORMAT_YUV420;
        f.Width=(w+15)&~15;f.Height=(h+15)&~15;f.CropW=w;f.CropH=h;
        f.PicStruct=MFX_PICSTRUCT_PROGRESSIVE;f.FrameRateExtN=rate;f.FrameRateExtD=1;
        params.IOPattern=MFX_IOPATTERN_IN_SYSTEM_MEMORY;params.AsyncDepth=1;
        auto status=setup(session,&params);
        if(status<0||status==MFX_WRN_PARTIAL_ACCELERATION)return E_FAIL;
        frame.Info=f;
        surface.reset(new(std::nothrow) BYTE[f.Width*f.Height*3/2]());
        if(!surface)return E_OUTOFMEMORY;
        frame.Data.Pitch=f.Width;frame.Data.Y=surface.get();frame.Data.UV=surface.get()+f.Width*f.Height;
        return S_OK;
    }
    HRESULT tune(UINT bits){
        params.mfx.TargetKbps=bits/1000;
        return reset(session,&params)<0?E_FAIL:S_OK;
    }
    HRESULT encode(BYTE* pixels,int stride,BYTE* output,int n,int* result){
        if(frame.Data.Locked)return E_PENDING;
        auto& f=frame.Info;
        convert(pixels,stride,surface.get(),f.CropW,f.CropH,f.Width,f.Height);
        mfxBitstream packet{};packet.Data=output;packet.MaxLength=n;
        mfxSyncPoint done=nullptr;
        mfxStatus status;
        for(int retry=0;;retry++){
            status=encodeFrame(session,nullptr,&frame,&packet,&done);
            if(status!=MFX_WRN_DEVICE_BUSY||done||retry>=10)break;
            Sleep(1);
        }
        if(status<0||!done)return MAKE_HRESULT(SEVERITY_ERROR,FACILITY_ITF,0x1000-status);
        status=sync(session,done,500);
        if(status!=MFX_ERR_NONE)return MAKE_HRESULT(SEVERITY_ERROR,FACILITY_ITF,0x2000-status);
        if(!packet.DataLength)return S_OK;
        if(packet.DataOffset+packet.DataLength>(UINT)n)return E_INVALIDARG;
        if(packet.DataOffset)memmove(output,output+packet.DataOffset,packet.DataLength);
        *result=packet.DataLength;
        return S_OK;
    }
};
