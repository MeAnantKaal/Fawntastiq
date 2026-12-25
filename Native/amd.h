// AMD drivers register their hardware AVC encoder as an asynchronous MFT.
struct AmdTransform {
    ComPtr<IMFActivate> activation;
    ComPtr<IMFMediaEventGenerator> events;
    int pending=0;
    ~AmdTransform(){if(activation)activation->ShutdownObject();}
    HRESULT open(ComPtr<IMFTransform>& transform){
        MFT_REGISTER_TYPE_INFO input{MFMediaType_Video,MFVideoFormat_NV12},output{MFMediaType_Video,MFVideoFormat_H264};
        IMFActivate** list=nullptr;
        UINT32 count=0;
        TRY(MFTEnumEx(MFT_CATEGORY_VIDEO_ENCODER,MFT_ENUM_FLAG_HARDWARE|MFT_ENUM_FLAG_SORTANDFILTER,&input,&output,&list,&count));
        for(UINT32 i=0;i<count;i++){
            WCHAR name[256]={},vendor[128]={};
            list[i]->GetString(MFT_FRIENDLY_NAME_Attribute,name,256,nullptr);
            list[i]->GetString(MFT_ENUM_HARDWARE_VENDOR_ID_Attribute,vendor,128,nullptr);
            if(wcsstr(name,L"AMD")||wcsstr(vendor,L"1002"))activation=list[i];
            list[i]->Release();
        }
        CoTaskMemFree(list);
        if(!activation)return E_NOINTERFACE;
        TRY(activation->ActivateObject(IID_PPV_ARGS(&transform)));
        ComPtr<IMFAttributes> attrs;
        TRY(transform->GetAttributes(&attrs));
        TRY(attrs->SetUINT32(MF_TRANSFORM_ASYNC_UNLOCK,TRUE));
        return transform.As(&events);
    }
    HRESULT wait(MediaEventType wanted){
        if(wanted==METransformNeedInput&&pending){--pending;return S_OK;}
        auto limit=GetTickCount64()+200;
        while(GetTickCount64()<limit){
            ComPtr<IMFMediaEvent> event;
            HRESULT hr=events->GetEvent(MF_EVENT_FLAG_NO_WAIT,&event);
            if(hr==MF_E_NO_EVENTS_AVAILABLE){Sleep(1);continue;}
            TRY(hr);
            MediaEventType type;
            TRY(event->GetType(&type));
            TRY(event->GetStatus(&hr));TRY(hr);
            if(type==wanted)return S_OK;
            if(type==METransformNeedInput)++pending;
            if(type==MEError||type==METransformHaveOutput)return E_FAIL;
        }
        return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
    }
};
