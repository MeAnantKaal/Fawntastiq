// Desktop Duplication is limited to the primary output and a single approved session.
struct Duplication {
    ComPtr<ID3D11Device> device;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<IDXGIOutputDuplication> source;
    ComPtr<ID3D11Texture2D> staging;
    int width,height;
    bool valid=false;
    HRESULT init(int w,int h){
        width=w;height=h;
        ComPtr<IDXGIFactory1> factory;
        TRY(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
        for(UINT i=0;;++i){
            ComPtr<IDXGIAdapter1> adapter;
            TRY(factory->EnumAdapters1(i,&adapter));
            for(UINT j=0;;++j){
                ComPtr<IDXGIOutput> output;
                if(FAILED(adapter->EnumOutputs(j,&output)))break;
                DXGI_OUTPUT_DESC desc{};
                TRY(output->GetDesc(&desc));
                auto r=desc.DesktopCoordinates;
                if(!desc.AttachedToDesktop||r.left||r.top||r.right!=w||r.bottom!=h)continue;
                if(desc.Rotation!=DXGI_MODE_ROTATION_IDENTITY)return E_FAIL;
                TRY(D3D11CreateDevice(adapter.Get(),D3D_DRIVER_TYPE_UNKNOWN,nullptr,0,nullptr,0,D3D11_SDK_VERSION,&device,nullptr,&context));
                ComPtr<IDXGIOutput1> out;
                TRY(output.As(&out));
                TRY(out->DuplicateOutput(device.Get(),&source));
                D3D11_TEXTURE2D_DESC d{};
                d.Width=w;d.Height=h;d.MipLevels=d.ArraySize=d.SampleDesc.Count=1;
                d.Format=DXGI_FORMAT_B8G8R8A8_UNORM;d.Usage=D3D11_USAGE_STAGING;
                d.CPUAccessFlags=D3D11_CPU_ACCESS_READ;
                return device->CreateTexture2D(&d,nullptr,&staging);
            }
        }
    }
    HRESULT read(BYTE* pixels,int w,int h,bool force){
        if(!pixels||w<1||h<1||w>2560||h>2560)return E_INVALIDARG;
        DXGI_OUTDUPL_FRAME_INFO info{};
        ComPtr<IDXGIResource> resource;
        HRESULT hr=source->AcquireNextFrame(valid?0:80,&info,&resource);
        if(hr==DXGI_ERROR_WAIT_TIMEOUT){
            if(!valid)return E_FAIL;
            if(!force)return S_FALSE;
        }else{
            TRY(hr);
            ComPtr<ID3D11Texture2D> tex;
            hr=resource.As(&tex);
            if(SUCCEEDED(hr)){
                D3D11_TEXTURE2D_DESC d;
                tex->GetDesc(&d);
                if(d.Width!=(UINT)width||d.Height!=(UINT)height||d.Format!=DXGI_FORMAT_B8G8R8A8_UNORM)hr=E_FAIL;
                else if(!valid||info.LastPresentTime.QuadPart)context->CopyResource(staging.Get(),tex.Get());
            }
            TRY(source->ReleaseFrame());
            TRY(hr);
            if(valid&&!force&&!info.LastPresentTime.QuadPart)return S_FALSE;
            valid=true;
        }
        D3D11_MAPPED_SUBRESOURCE map;
        TRY(context->Map(staging.Get(),0,D3D11_MAP_READ,0,&map));
        if(w==width&&h==height){
            for(int y=0;y<h;y++)memcpy(pixels+y*w*4,(BYTE*)map.pData+y*map.RowPitch,w*4);
        }else{
            // Scale the mapped BGRA image using fixed point bilinear interpolation.
            int offsets[2560];
            for(int x=0;x<w;x++)offsets[x]=std::max(0,(int)((2LL*x+1)*width*128/w)-128);
            bands(w,h,[&](int begin,int end){
                for(int y=begin;y<end;y++){
                    int sy=std::max(0,(int)((2LL*y+1)*height*128/h)-128),fy=sy&255;
                    auto a=(BYTE*)map.pData+(sy>>8)*map.RowPitch;
                    auto b=(sy>>8)<height-1?a+map.RowPitch:a;
                    auto dst=pixels+y*w*4;
                    for(int x=0;x<w;x++){
                        int sx=offsets[x],fx=sx&255;
                        int l=(sx>>8)*4,r=std::min(l+4,(width-1)*4);
                        for(int k=0;k<3;k++)
                            *dst++=(BYTE)(((a[l+k]*(256-fx)+a[r+k]*fx)*(256-fy)+(b[l+k]*(256-fx)+b[r+k]*fx)*fy+32768)>>16);
                        *dst++=255;
                    }
                }
            });
        }
        context->Unmap(staging.Get(),0);
        return S_OK;
    }
};
API HRESULT StartCapture(int w,int h,Duplication** handle){
    Apartment apartment;
    auto p=new(std::nothrow)Duplication{};
    if(!p)return E_OUTOFMEMORY;
    auto hr=p->init(w,h);
    if(FAILED(hr))delete p;else *handle=p;
    return hr;
}
API HRESULT ReadCapture(Duplication* p,BYTE* pixels,int w,int h,int force){
    Apartment apartment;
    return p->read(pixels,w,h,force!=0);
}
API void EndCapture(Duplication* p){Apartment apartment;delete p;}
