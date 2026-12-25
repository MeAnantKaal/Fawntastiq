#include "nvEncodeAPI.h"

#define NVTRY(call) do {auto status=(call); if(status!=NV_ENC_SUCCESS) return MAKE_HRESULT(SEVERITY_ERROR,FACILITY_ITF,status);}while(0)
struct NvEncoder {
    NV_ENCODE_API_FUNCTION_LIST api{};
    ComPtr<ID3D11Device> device;
    void* session=nullptr;
    NV_ENC_INPUT_PTR input=nullptr;
    NV_ENC_OUTPUT_PTR output=nullptr;
    NV_ENC_INITIALIZE_PARAMS options{};
    NV_ENC_CONFIG config{};
    ~NvEncoder(){
        if(!session)return;
        if(input)api.nvEncDestroyInputBuffer(session,input);
        if(output)api.nvEncDestroyBitstreamBuffer(session,output);
        api.nvEncDestroyEncoder(session);
    }
    HRESULT init(int w,int h,int fps,int bits){
        ComPtr<IDXGIFactory1> factory;
        TRY(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
        ComPtr<IDXGIAdapter1> adapter;
        for(UINT i=0;;i++){
            TRY(factory->EnumAdapters1(i,adapter.ReleaseAndGetAddressOf()));
            DXGI_ADAPTER_DESC1 d{};
            TRY(adapter->GetDesc1(&d));
            if(d.VendorId==0x10DE)break;
        }
        static auto library=LoadLibraryExW(L"nvEncodeAPI64.dll",nullptr,LOAD_LIBRARY_SEARCH_SYSTEM32);
        if(!library)return E_NOINTERFACE;
        auto create=reinterpret_cast<decltype(&NvEncodeAPICreateInstance)>(GetProcAddress(library,"NvEncodeAPICreateInstance"));
        if(!create)return E_NOINTERFACE;
        api.version=NV_ENCODE_API_FUNCTION_LIST_VER;
        NVTRY(create(&api));
        TRY(D3D11CreateDevice(adapter.Get(),D3D_DRIVER_TYPE_UNKNOWN,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&device,nullptr,nullptr));
        NV_ENC_OPEN_ENCODE_SESSION_EX_PARAMS open{};
        open.version=NV_ENC_OPEN_ENCODE_SESSION_EX_PARAMS_VER;
        open.apiVersion=NVENCAPI_VERSION;
        open.device=device.Get();
        open.deviceType=NV_ENC_DEVICE_TYPE_DIRECTX;
        NVTRY(api.nvEncOpenEncodeSessionEx(&open,&session));
        options.version=NV_ENC_INITIALIZE_PARAMS_VER;
        options.encodeGUID=NV_ENC_CODEC_H264_GUID;
        options.presetGUID=NV_ENC_PRESET_P2_GUID;
        options.tuningInfo=NV_ENC_TUNING_INFO_ULTRA_LOW_LATENCY;
        NV_ENC_PRESET_CONFIG preset{};
        preset.version=NV_ENC_PRESET_CONFIG_VER;
        preset.presetCfg.version=NV_ENC_CONFIG_VER;
        NVTRY(api.nvEncGetEncodePresetConfigEx(session,options.encodeGUID,options.presetGUID,options.tuningInfo,&preset));
        config=preset.presetCfg;
        config.frameIntervalP=1;
        config.gopLength=fps*2;
        config.encodeCodecConfig.h264Config.idrPeriod=fps*2;
        config.encodeCodecConfig.h264Config.repeatSPSPPS=1;
        config.rcParams.rateControlMode=NV_ENC_PARAMS_RC_CBR;
        config.rcParams.averageBitRate=bits;
        config.rcParams.enableLookahead=0;
        config.rcParams.zeroReorderDelay=1;
        options.encodeWidth=options.darWidth=w;
        options.encodeHeight=options.darHeight=h;
        options.frameRateNum=fps;
        options.frameRateDen=1;
        options.enablePTD=1;
        options.encodeConfig=&config;
        NVTRY(api.nvEncInitializeEncoder(session,&options));
        NV_ENC_CREATE_INPUT_BUFFER in{};
        in.version=NV_ENC_CREATE_INPUT_BUFFER_VER;
        in.width=w;in.height=h;in.bufferFmt=NV_ENC_BUFFER_FORMAT_ARGB;
        NVTRY(api.nvEncCreateInputBuffer(session,&in));
        input=in.inputBuffer;
        NV_ENC_CREATE_BITSTREAM_BUFFER out{};
        out.version=NV_ENC_CREATE_BITSTREAM_BUFFER_VER;
        NVTRY(api.nvEncCreateBitstreamBuffer(session,&out));
        output=out.bitstreamBuffer;
        return S_OK;
    }
    HRESULT encode(BYTE* pixels,int stride,BYTE* bytes,int count,int* result){
        NV_ENC_LOCK_INPUT_BUFFER lock{};
        lock.version=NV_ENC_LOCK_INPUT_BUFFER_VER;
        lock.inputBuffer=input;
        NVTRY(api.nvEncLockInputBuffer(session,&lock));
        for(UINT y=0;y<options.encodeHeight;y++)
            memcpy((BYTE*)lock.bufferDataPtr+y*lock.pitch,pixels+y*stride,options.encodeWidth*4);
        NVTRY(api.nvEncUnlockInputBuffer(session,input));
        NV_ENC_PIC_PARAMS pic{};
        pic.version=NV_ENC_PIC_PARAMS_VER;
        pic.inputBuffer=input;
        pic.outputBitstream=output;
        pic.inputWidth=options.encodeWidth;
        pic.inputHeight=options.encodeHeight;
        pic.inputPitch=lock.pitch;
        pic.bufferFmt=NV_ENC_BUFFER_FORMAT_ARGB;
        pic.pictureStruct=NV_ENC_PIC_STRUCT_FRAME;
        NVTRY(api.nvEncEncodePicture(session,&pic));
        NV_ENC_LOCK_BITSTREAM data{};
        data.version=NV_ENC_LOCK_BITSTREAM_VER;
        data.outputBitstream=output;
        NVTRY(api.nvEncLockBitstream(session,&data));
        if(data.bitstreamSizeInBytes<=(UINT)count){
            *result=data.bitstreamSizeInBytes;
            memcpy(bytes,data.bitstreamBufferPtr,*result);
        }
        NVTRY(api.nvEncUnlockBitstream(session,output));
        return *result?S_OK:E_FAIL;
    }
};
#undef NVTRY
