#define NOMINMAX
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <dwmapi.h>
#include <d3d11.h>
#include <wincodec.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Foundation.Collections.h>
#include <winrt/Windows.Foundation.Metadata.h>
#include <winrt/Windows.Security.Authorization.AppCapabilityAccess.h>
#include <winrt/Windows.Globalization.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <winrt/Windows.Graphics.Imaging.h>
#include <winrt/Windows.Media.Ocr.h>
#include <winrt/Windows.Storage.Streams.h>
#include <algorithm>
#include <atomic>
#include <new>
#include <cmath>
#include <string>
#include <array>
#include <vector>

namespace {
using namespace winrt;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::Imaging;
using winrt::Windows::Media::Ocr::OcrEngine;
using winrt::Windows::Storage::Streams::Buffer;
using winrt::Windows::Graphics::DirectX::DirectXPixelFormat;
using winrt::Windows::Graphics::DirectX::Direct3D11::IDirect3DDevice;
using SurfaceAccess = ::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess;
using LineSink = void (__cdecl*)(const wchar_t*, int, int, int, int);
using BenchSink = void (__cdecl*)(const BYTE*, int, int, int);

struct Apartment {
    Apartment() { init_apartment(apartment_type::multi_threaded); }
    ~Apartment() { uninit_apartment(); }
};

namespace border {
using namespace winrt::Windows::Security::Authorization::AppCapabilityAccess;
using Status=AppCapabilityAccessStatus;
using winrt::Windows::Foundation::Metadata::ApiInformation;
using winrt::Windows::Foundation::AsyncStatus;
enum Result : int { Default=0, Enabled=1, Pending=2, Unsupported=-1, Denied=-2, Capability=-3, Failed=-4 };

// Publish the user's selection and its generation together. A late dialog or
// a stale session can never resurrect a cleared or superseded selection.
struct Selection { uint32_t generation; int status; };
static_assert(sizeof(Selection)==8 && std::atomic<Selection>::is_always_lock_free);
std::atomic<Selection> current{Selection{0,Default}};

bool valid(Selection expected) noexcept {
    auto active=current.load();
    return active.generation==expected.generation && active.status==expected.status;
}
void finish(Selection expected,int result) noexcept {
    current.compare_exchange_strong(expected,Selection{expected.generation,result});
}
int failure(HRESULT hr) noexcept {
    if (hr==HRESULT_FROM_WIN32(APPMODEL_ERROR_NO_PACKAGE) ||
        hr==HRESULT_FROM_WIN32(APPMODEL_ERROR_NO_APPLICATION)) return Capability;
    if (hr==E_NOINTERFACE || hr==REGDB_E_CLASSNOTREG || hr==E_NOTIMPL ||
        hr==HRESULT_FROM_WIN32(ERROR_NOT_SUPPORTED)) return Unsupported;
    if (hr==E_ACCESSDENIED || hr==E_ABORT || hr==HRESULT_FROM_WIN32(ERROR_CANCELLED) ||
        hr==HRESULT_FROM_WIN32(ERROR_ACCESS_DISABLED_BY_POLICY)) return Denied;
    return Failed;
}
int translate(Status result,bool click) noexcept {
    switch (result) {
    case Status::Allowed: return Enabled;
    case Status::NotDeclaredByApp: return Capability;
    case Status::UserPromptRequired: return click ? Denied : Default;
    case Status::DeniedByUser:
    case Status::DeniedBySystem: return Denied;
    default: return Failed;
    }
}

struct SystemPermission {
    bool supported() const {
        return ApiInformation::IsMethodPresent(L"Windows.Graphics.Capture.GraphicsCaptureAccess",L"RequestAccessAsync") &&
            ApiInformation::IsWriteablePropertyPresent(L"Windows.Graphics.Capture.GraphicsCaptureSession",L"IsBorderRequired") &&
            GraphicsCaptureSession::IsSupported();
    }
    Status check() const {
        return AppCapability::Create(L"graphicsCaptureWithoutBorder").CheckAccess();
    }
    Status request(Selection ticket) const {
        // Only a new explicit click reaches this API. Do not preflight package
        // identity or substitute the separate Programmatic capture capability.
        auto op=GraphicsCaptureAccess::RequestAccessAsync(GraphicsCaptureAccessKind::Borderless);
        auto limit=GetTickCount64()+120000;
        while (op.Status()==AsyncStatus::Started) {
            if (!valid(ticket) || GetTickCount64()>=limit) {
                op.Cancel();
                throw hresult_error(HRESULT_FROM_WIN32(ERROR_TIMEOUT));
            }
            Sleep(50); // Dedicated to this short-lived thread-pool callback.
        }
        if (op.Status()==AsyncStatus::Canceled) return Status::DeniedByUser;
        return op.GetResults();
    }
};

template<class Permission>
int authorize(Permission const& system,bool click,Selection ticket) noexcept {
    try {
        if (!system.supported()) return Unsupported;
        if (!valid(ticket)) return Default;
        // Silent restore must not call any request function.
        return translate(click ? system.request(ticket) : system.check(),click);
    } catch (hresult_error const& ex) { return failure(ex.code()); }
    catch (...) { return Failed; }
}

struct Work { Selection ticket; bool click; HMODULE dll; };
void CALLBACK run(PTP_CALLBACK_INSTANCE instance,void* context) noexcept {
    auto job=static_cast<Work*>(context);
    auto ticket=job->ticket;
    bool click=job->click;
    FreeLibraryWhenCallbackReturns(instance,job->dll);
    delete job;
    if (!valid(ticket)) return;
    int result=Failed;
    try {
        Apartment apartment;
        result=authorize(SystemPermission{},click,ticket);
    } catch (hresult_error const& ex) { result=failure(ex.code()); }
    catch (...) {}
    finish(ticket,result);
}
bool enqueue(Selection ticket,bool click) noexcept {
    HMODULE dll{};
    if (!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
            reinterpret_cast<LPCWSTR>(&current),&dll)) return false;
    auto job=new(std::nothrow) Work{ticket,click,dll};
    if (job && TrySubmitThreadpoolCallback(run,job,nullptr)) return true;
    delete job;
    FreeLibrary(dll);
    return false;
}

template<class Submit>
int select(int mode,Submit submit) noexcept {
    Selection before=current.load();
    if (mode==2) return before.status;
    if (mode!=0 && mode!=1 && mode!=3) return Failed;
    for (;;) {
        if (mode!=0 && (before.status==Pending || before.status==Enabled)) return before.status;
        Selection next{before.generation+1,mode==0 ? Default : Pending};
        if (!current.compare_exchange_weak(before,next)) continue;
        if (mode==0) return Default;
        if (!submit(next,mode==1)) finish(next,Failed);
        return current.load().status;
    }
}

// false means discard the modified, unstarted session and use a brand new
// default session. In particular, a throwing setter may have changed state.
template<class Session>
bool configure(Session const& session,Selection ticket) noexcept {
    if (!valid(ticket)) return false;
    if (ticket.status!=Enabled) return true;
    try {
        auto v3=session.template try_as<IGraphicsCaptureSession3>();
        if (!v3) { finish(ticket,Unsupported); return false; }
        v3.IsBorderRequired(false);
        if (v3.IsBorderRequired()) { finish(ticket,Denied); return false; }
        return valid(ticket);
    } catch (hresult_error const& ex) { finish(ticket,failure(ex.code())); }
    catch (...) { finish(ticket,Failed); }
    return false;
}
}
struct PhysicalPixels {
    DPI_AWARENESS_CONTEXT old = SetThreadDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    ~PhysicalPixels() { if (old) SetThreadDpiAwarenessContext(old); }
};
template<class T> struct ScopedClose {
    T const& object;
    ~ScopedClose() { try { object.Close(); } catch (...) {} }
};
void require(bool ok, const wchar_t* reason) {
    if (!ok) throw reason;
}
void checkTime(ULONGLONG deadline) {
    require(GetTickCount64() < deadline, L"识别超时，请重试。");
}
void validateSize(UINT w, UINT h) {
    require(w && h && w <= 10000 && h <= 10000 && uint64_t(w)*h <= 24000000,
        L"图像为空或过大，限单边 10000 像素、总计 2400 万像素。");
}
OcrEngine chinese() {
    for (auto tag : { L"zh-Hans-CN", L"zh-Hans", L"zh-CN" }) {
        auto engine = OcrEngine::TryCreateFromLanguage(winrt::Windows::Globalization::Language(tag));
        if (engine) return engine;
    }
    throw L"未找到 Windows 简体中文 OCR 语言包，请使用手动查询。";
}
struct Gpu {
    com_ptr<ID3D11Device> device;
    com_ptr<ID3D11DeviceContext> context;
    IDirect3DDevice projected{nullptr};
    Gpu() {
        check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION,
            device.put(), nullptr, context.put()));
        com_ptr<::IInspectable> inspectable;
        check_hresult(CreateDirect3D11DeviceFromDXGIDevice(device.as<IDXGIDevice>().get(), inspectable.put()));
        projected = inspectable.as<IDirect3DDevice>();
    }
};

struct Target {
    HWND hwnd;
    DWORD pid, tid;
    void verify() const {
        DWORD current{};
        require(hwnd && hwnd != GetDesktopWindow() && hwnd != GetShellWindow()
            && GetAncestor(hwnd, GA_ROOT) == hwnd && tid && pid
            && GetWindowThreadProcessId(hwnd, &current) == tid && current == pid,
            L"目标窗口已关闭或无效，请重新选择。");
        wchar_t name[128]{};
        require(GetClassNameW(hwnd, name, 128) && _wcsicmp(name,L"Progman")
            && _wcsicmp(name,L"WorkerW") && _wcsicmp(name,L"Shell_TrayWnd")
            && _wcsicmp(name,L"Shell_SecondaryTrayWnd"), L"不能捕获桌面或系统外壳。");
        DWORD hidden{};
        require(GetForegroundWindow()==hwnd && IsWindowVisible(hwnd) && !IsIconic(hwnd)
            && SUCCEEDED(DwmGetWindowAttribute(hwnd,DWMWA_CLOAKED,&hidden,sizeof hidden)) && !hidden,
            L"窗口不可见或已最小化，请还原后重试。");
    }
    RECT client() const {
        RECT r{};
        POINT origin{};
        require(GetClientRect(hwnd,&r) && ClientToScreen(hwnd,&origin) && r.right > 0 && r.bottom > 0,
            L"无法获取窗口客户区。");
        OffsetRect(&r,origin.x,origin.y);
        return r;
    }
    RECT crop(int w,int h) const {
        RECT c = client(), dwm{}, outer{};
        if (c.right-c.left == w && c.bottom-c.top == h) return {0,0,w,h};
        DwmGetWindowAttribute(hwnd,DWMWA_EXTENDED_FRAME_BOUNDS,&dwm,sizeof dwm);
        GetWindowRect(hwnd,&outer);
        for (auto const& bounds : {dwm,outer}) {
            if (bounds.right-bounds.left == w && bounds.bottom-bounds.top == h
                && bounds.left <= c.left && bounds.top <= c.top && bounds.right >= c.right && bounds.bottom >= c.bottom) {
                OffsetRect(&c,-bounds.left,-bounds.top);
                return c;
            }
        }
        throw L"窗口边界或缩放已改变，请待窗口稳定后重试。";
    }
};

// Read back only the client area. The D3D driver may pad each row.
Buffer pixels(Gpu& gpu, Direct3D11CaptureFrame const& frame, RECT const& region, ULONGLONG deadline) {
    com_ptr<ID3D11Texture2D> texture;
    check_hresult(frame.Surface().as<SurfaceAccess>()->GetInterface(IID_PPV_ARGS(texture.put())));
    require(bool(texture), L"无法读取 GPU 纹理。");
    D3D11_TEXTURE2D_DESC desc{};
    texture->GetDesc(&desc);
    require(desc.Format == DXGI_FORMAT_B8G8R8A8_UNORM && desc.Width >= UINT(region.right)
        && desc.Height >= UINT(region.bottom), L"GPU 帧尺寸或格式无效。");
    desc.Width = region.right - region.left;
    desc.Height = region.bottom - region.top;
    desc.Usage = D3D11_USAGE_STAGING;
    desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    desc.BindFlags = desc.MiscFlags = 0;
    com_ptr<ID3D11Texture2D> staging;
    check_hresult(gpu.device->CreateTexture2D(&desc,nullptr,staging.put()));
    D3D11_BOX src{UINT(region.left),UINT(region.top),0,UINT(region.right),UINT(region.bottom),1};
    gpu.context->CopySubresourceRegion(staging.get(),0,0,0,0,texture.get(),0,&src);
    gpu.context->Flush();
    auto pitch = desc.Width * 4;
    Buffer data(pitch*desc.Height);
    data.Length(data.Capacity());
    auto dst = data.data();
    D3D11_MAPPED_SUBRESOURCE mapped{};
    for (;;) {
        checkTime(deadline);
        auto hr = gpu.context->Map(staging.get(),0,D3D11_MAP_READ,D3D11_MAP_FLAG_DO_NOT_WAIT,&mapped);
        if (hr != DXGI_ERROR_WAS_STILL_DRAWING) { check_hresult(hr); break; }
        Sleep(3);
    }
    for (UINT y=0;y<desc.Height;++y)
        memcpy(dst+y*pitch,static_cast<BYTE*>(mapped.pData)+y*mapped.RowPitch,pitch);
    gpu.context->Unmap(staging.get(),0);
    return data;
}

Buffer capture(Target const& target, int& w, int& h, ULONGLONG deadline) {
    PhysicalPixels dpi;
    require(dpi.old != nullptr,L"无法切换到物理像素坐标。");
    target.verify();
    require(GraphicsCaptureSession::IsSupported(),L"当前 Windows 环境不支持窗口捕获。");
    Gpu gpu;
    auto factory = get_activation_factory<GraphicsCaptureItem,IGraphicsCaptureItemInterop>();
    GraphicsCaptureItem item{nullptr};
    checkTime(deadline);
    target.verify();
    check_hresult(factory->CreateForWindow(target.hwnd,guid_of<GraphicsCaptureItem>(),put_abi(item)));
    target.verify();
    auto size = item.Size();
    validateSize(size.Width,size.Height);
    auto region = target.crop(size.Width,size.Height);
    auto limit = std::min(deadline,GetTickCount64()+1800);
    for (int attempt=0;attempt<2 && GetTickCount64()<limit;++attempt) {
        auto pool = Direct3D11CaptureFramePool::CreateFreeThreaded(gpu.projected,
            DirectXPixelFormat::B8G8R8A8UIntNormalized,2,size);
        ScopedClose<Direct3D11CaptureFramePool> closePool{pool};
        auto session = pool.CreateCaptureSession(item);
        ScopedClose<GraphicsCaptureSession> closeSession{session};
        if (auto v2 = session.try_as<IGraphicsCaptureSession2>()) v2.IsCursorCaptureEnabled(false);
        if (auto v6 = session.try_as<IGraphicsCaptureSession6>()) v6.IncludeSecondaryWindows(false);
        auto ticket=border::current.load();
        bool optional=attempt==0 && ticket.status==border::Enabled;
        if (optional && !border::configure(session,ticket)) continue;
        checkTime(deadline);
        target.verify();
        if (optional && !border::valid(ticket)) continue;
        try { session.StartCapture(); }
        catch (hresult_error const& ex) {
            if (optional) border::finish(ticket,border::failure(ex.code()));
            throw; // never retry an actual capture failure
        }
        while (GetTickCount64() < limit) {
            target.verify();
            if (optional && !border::valid(ticket)) break;
            auto frame = pool.TryGetNextFrame();
            if (!frame) { Sleep(10); continue; }
            ScopedClose<Direct3D11CaptureFrame> closeFrame{frame};
            target.verify();
            auto actual = frame.ContentSize();
            require(actual.Width == size.Width && actual.Height == size.Height,L"窗口尺寸变化，请重试。");
            auto current = target.crop(size.Width,size.Height);
            require(EqualRect(&region,&current),L"客户区尺寸变化，请重试。");
            w = region.right-region.left;
            h = region.bottom-region.top;
            return pixels(gpu,frame,region,limit);
        }
        break; // an in-flight cancellation drops this frame, never recaptures
    }
    throw L"没有收到 GPU 帧，请检查窗口状态与捕获权限。";
}

// Decode only explicitly selected, bounded in-memory PNG/JPEG/BMP/WebP data.
Buffer decode(BYTE* bytes, DWORD count, int& w, int& h) {
    require(bytes && count && count <= 32*1024*1024,L"图片大小错误。");
    auto factory = create_instance<IWICImagingFactory>(CLSID_WICImagingFactory);
    com_ptr<IWICStream> stream;
    check_hresult(factory->CreateStream(stream.put()));
    check_hresult(stream->InitializeFromMemory(bytes,count));
    GUID kind{};
    if (count>=8 && !memcmp(bytes,"\x89PNG\r\n\x1a\n",8)) kind = GUID_ContainerFormatPng;
    else if (count>=2 && bytes[0]==0xff && bytes[1]==0xd8) kind = GUID_ContainerFormatJpeg;
    else if (count>=2 && bytes[0]=='B' && bytes[1]=='M') kind = GUID_ContainerFormatBmp;
    else if (count>=12 && !memcmp(bytes,"RIFF",4) && !memcmp(bytes+8,"WEBP",4)) kind = GUID_ContainerFormatWebp;
    else throw L"请选择 PNG、JPEG、BMP 或 WebP 图片。";
    com_ptr<IWICBitmapDecoder> decoder;
    auto hr = factory->CreateDecoder(kind,&GUID_VendorMicrosoft,decoder.put());
    if (kind == GUID_ContainerFormatWebp && FAILED(hr))
        throw L"当前系统没有可用的 WebP 解码器，请使用 PNG 图片。";
    check_hresult(hr);
    check_hresult(decoder->Initialize(stream.get(),WICDecodeMetadataCacheOnDemand));
    com_ptr<IWICBitmapFrameDecode> frame;
    check_hresult(decoder->GetFrame(0,frame.put()));
    UINT width{}, height{};
    check_hresult(frame->GetSize(&width,&height));
    validateSize(width,height);
    w = width;
    h = height;
    com_ptr<IWICBitmapSource> bgra;
    check_hresult(WICConvertBitmapSource(GUID_WICPixelFormat32bppPBGRA,frame.get(),bgra.put()));
    Buffer data(width*height*4);
    data.Length(data.Capacity());
    check_hresult(bgra->CopyPixels(nullptr,width*4,data.Length(),data.data()));
    return data;
}

Buffer resizePixels(Buffer const& data, int w, int h, int width, int height) {
    auto factory = create_instance<IWICImagingFactory>(CLSID_WICImagingFactory);
    com_ptr<IWICBitmap> source;
    check_hresult(factory->CreateBitmapFromMemory(w,h,GUID_WICPixelFormat32bppBGR,w*4,
        data.Length(),data.data(),source.put()));
    com_ptr<IWICBitmapScaler> scaler;
    check_hresult(factory->CreateBitmapScaler(scaler.put()));
    check_hresult(scaler->Initialize(source.get(),width,height,WICBitmapInterpolationModeHighQualityCubic));
    Buffer scaled(width*height*4);
    scaled.Length(scaled.Capacity());
    check_hresult(scaler->CopyPixels(nullptr,width*4,scaled.Length(),scaled.data()));
    return scaled;
}

auto readText(OcrEngine const& engine, Buffer const& input, int w, int h, ULONGLONG deadline) {
    auto bitmap = SoftwareBitmap::CreateCopyFromBuffer(input,BitmapPixelFormat::Bgra8,
        w,h,BitmapAlphaMode::Ignore);
    checkTime(deadline);
    auto operation = engine.RecognizeAsync(bitmap);
    auto now = GetTickCount64();
    if (now >= deadline || operation.wait_for(std::chrono::milliseconds(deadline-now))
        == winrt::Windows::Foundation::AsyncStatus::Started) {
        operation.Cancel();
        throw L"中文 OCR 超时，请尝试较小的窗口。";
    }
    return operation.GetResults();
}

struct TextBox {
    std::wstring text;
    int x,y,w,h;
};

std::vector<TextBox> boxes(winrt::Windows::Media::Ocr::OcrResult const& result,
                           int w, int h, int ow, int oh) {
    std::vector<TextBox> output;
    const double sx = double(w)/ow, sy = double(h)/oh;
    for (auto const& line : result.Lines()) {
        int x=w,y=h,r=0,b=0;
        for (auto const& word : line.Words()) {
            auto box = word.BoundingRect();
            x = std::min(x,int(std::floor(box.X*sx)));
            y = std::min(y,int(std::floor(box.Y*sy)));
            r = std::max(r,int(std::ceil((box.X+box.Width)*sx)));
            b = std::max(b,int(std::ceil((box.Y+box.Height)*sy)));
        }
        x=std::max(0,x); y=std::max(0,y);
        r=std::min(w,r); b=std::min(h,b);
        auto text = line.Text();
        if (r<=x || b<=y || text.empty()) continue;
        std::wstring simple(text.size()+1,0);
        int copied = LCMapStringEx(L"zh-CN",LCMAP_SIMPLIFIED_CHINESE,text.c_str(),-1,
            simple.data(),int(simple.size()),nullptr,nullptr,0);
        if (copied>0) simple.resize(copied-1);
        else simple = text.c_str();
        output.push_back({std::move(simple),x,y,r-x,b-y});
    }
    return output;
}

// Only retry small side labels when at least three short text boxes line up
// in the opposite column. This pass never tries to identify heroes or scenes.
void sideLabels(OcrEngine const& engine, Buffer const& bgra, int w, int h,
                std::vector<TextBox>& lines, ULONGLONG deadline) {
    if (h<480 || w<1.70*h || w>1.86*h || GetTickCount64()+400>=deadline) return;
    constexpr int slots=5;
    constexpr double first=.177, spacing=1./9.;
    std::array<bool,slots> seen{};
    for (const auto& line : lines) {
        if (line.x<.86*w || line.x>.92*w || line.w>.08*w || line.h>.035*h) continue;
        double pos=((line.y+line.h*.5)/h-first)/spacing;
        int index=int(std::round(pos));
        if (index>=0 && index<slots && std::abs(pos-index)<.2) seen[index]=true;
    }
    if (std::count(seen.begin(),seen.end(),true)<3) return;

    // Pack the five small strips into a single OCR operation, excluding the
    // stats rows below. Keep the original origins for reverse mapping.
    const int left=w*92/1000, width=w*90/1000, height=h*48/1000;
    std::array<int,slots> top{};
    Buffer strips(width*height*slots*4);
    strips.Length(strips.Capacity());
    auto src=bgra.data(), dst=strips.data();
    for (int j=0;j<slots;++j) {
        top[j]=int(h*(first+j*spacing-.024));
        for (int y=0;y<height;++y)
            memcpy(dst+(j*height+y)*width*4,src+((top[j]+y)*w+left)*4,width*4);
    }
    const int ow=width*2600/w, oh=height*slots*2600/w;
    auto scaled=resizePixels(strips,width,height*slots,ow,oh);
    auto p=scaled.data();
    auto luma = [p](int i){return (p[i+1]*2+p[i+2]+p[i])/4;};
    // Estimate bright glyph intensity per row, robust to varying backgrounds.
    for (int j=0;j<slots;++j) {
        int hist[256]{}, count=0;
        for (int y=oh*(j*5+1)/25;y<oh*(j*5+4)/25;++y)
            for (int x=ow/14;x<ow*3/5;++x) {
                ++hist[luma((y*ow+x)*4)]; ++count;
            }
        int peak=0, rank=count*95/100;
        while (peak<255 && rank>=hist[peak]) rank-=hist[peak++];
        for (int y=(oh*j+slots-1)/slots;y<(oh*(j+1)+slots-1)/slots;++y)
            for (int x=0;x<ow;++x) {
                int i=(y*ow+x)*4;
                BYTE v=BYTE(std::clamp((luma(i)-peak+40)*6+128,0,255));
                p[i]=p[i+1]=p[i+2]=v;
            }
    }
    auto extra=boxes(readText(engine,scaled,ow,oh,deadline),width,height*slots,ow,oh);
    for (auto& line : extra) {
        int row=line.y/height;
        if (row>=slots || line.y+line.h>(row+1)*height || line.h<height/4 ||
            line.x>width/4 || line.w<line.h*2) continue;
        std::wstring key=line.text;
        key.erase(std::remove(key.begin(),key.end(),L' '),key.end());
        if (key.size()<3 || key.size()>8 || !std::all_of(key.begin(),key.end(),
            [](wchar_t c){return c>=0x3400 && c<=0x9fff;})) continue;
        line.x+=left;
        line.y+=top[row]-row*height;
        bool duplicate=std::any_of(lines.begin(),lines.end(),[&](TextBox const& l){
            return std::abs(l.x-line.x)<line.h && std::abs(l.y-line.y)<line.h && l.text==line.text;
        });
        if (!duplicate) lines.push_back(std::move(line));
    }
}

// Large frames can lose an entire row during OCR page layout. Look for an
// evenly spaced row of centered bright labels on dark non-black panels.
// Without visible card borders require all headings. Stay above the badge row.
struct TitleRow {
    int count=0, y=0;
    std::array<int,4> centers{};
};

TitleRow findTitles(Buffer const& image, int w, int h, int count) {
    TitleRow row;
    auto p=image.data();
    int radius=int(.118*h), half=int(.016*h);
    int step=std::max(2,h/560);
    for (int col=0;col<count;col++)
        row.centers[col]=int(std::round(w*.5+(col-(count-1)*.5)*h*.34));
    int best=0;
    for (int cy=h*396/1000;cy<=h*421/1000;cy+=half/3) {
        int score=0;
        for (int col=0;col<count;col++) {
            int cx=row.centers[col];
            int samples=0,ink=0,panel=0,blank=0,first=radius,last=-radius;
            for (int dy=-half;dy<=half;dy+=step) {
                auto scan=p+((cy+dy)*w+cx)*4;
                for (int dx=-radius;dx<=radius;dx+=step) {
                    auto pixel=scan+dx*4;
                    int b=pixel[0],g=pixel[1],r=pixel[2];
                    samples++;
                    if (r+g+b<16) blank++;
                    else if (b<110 && g<95 && r<85) panel++;
                    else if (r>170 && g>160 && b>120) {
                        ink++;
                        first=std::min(first,dx); last=std::max(last,dx);
                    }
                }
            }
            if (panel<samples*.48 || blank>samples*.15 || ink<samples*.018 ||
                ink>samples*.34 || last-first<.03*h || std::abs(first+last)>.046*h) {
                score=0; break;
            }
            score+=ink;
        }
        if (score>best) { best=score; row.count=count; row.y=cy; }
    }
    return row;
}

std::wstring compact(std::wstring text);

struct Panels {
    TitleRow row;
    std::array<bool,4> visible{};
    int strong=0, supported=0;
};

// Per-slot votes belong only to this frame. Fold width and case for Latin
// letters but keep digits, punctuation, and in particular the final '!'.
std::wstring voteKey(std::wstring const& source) {
    auto key=compact(source);
    for (auto& c:key) {
        if (c>=0xff01 && c<=0xff5e) c=wchar_t(c-0xfee0);
        if (c>=L'a' && c<=L'z') c=wchar_t(c-L'a'+L'A');
    }
    return key;
}

void fillTitles(OcrEngine const& engine, Buffer const& image, int w, int h,
                std::vector<TextBox>& lines, ULONGLONG deadline, Panels const& panels) {
    auto const& row=panels.row;
    auto slot=[&](TextBox const& l,int cx) {
        return std::abs(l.x+l.w*.5-cx)<.033*h && std::abs(l.y+l.h*.5-row.y)<.014*h &&
            l.h>=.011*h && l.h<=.037*h && l.w>=.026*h && l.w<=.28*h;
    };
    struct Vote { std::wstring key; TextBox box; int count; };
    std::array<std::vector<Vote>,4> votes;
    std::array<bool,4> done{};
    for (int i=0;i<row.count;++i)
        done[i]=!panels.visible[i] || std::any_of(lines.begin(),lines.end(),
            [&](TextBox const& l){return slot(l,row.centers[i]);});

    // At first, pack the strips to save OCR calls. Never accept a badge
    // below the heading or a box that straddles the boundary between strips.
    const int width=2*int(.1415*h), height=2*int(.027*h), top=row.y-height/2;
    auto src=image.data();
    auto observe=[&](int scale,int pick) {
        std::array<int,4> columns{};
        int n=0;
        for (int i=0;i<row.count;++i) if (!done[i] && (pick<0 || i==pick)) columns[n++]=i;
        if (!n || GetTickCount64()+15>=deadline) return;
        int rows=height*n;
        Buffer strips(width*rows*4);
        strips.Length(strips.Capacity());
        auto dst=strips.data();
        for (int j=0;j<n;++j) {
            int left=row.centers[columns[j]]-width/2;
            for (int y=0;y<height;++y)
                memcpy(dst+(j*height+y)*width*4,src+((top+y)*w+left)*4,width*4);
        }
        int ow=width*scale/100, oh=rows*scale/100;
        auto input=scale==100 ? strips : resizePixels(strips,width,rows,ow,oh);
        auto extra=boxes(readText(engine,input,ow,oh,deadline),width,rows,ow,oh);
        std::array<TextBox const*,4> candidate{};
        std::array<bool,4> duplicate{};
        for (auto& l:extra) {
            int j=l.y/height;
            if (j>=n || l.y+l.h>(j+1)*height) continue;
            int i=columns[j];
            l.x+=row.centers[i]-width/2;
            l.y+=top-height*j;
            if (!slot(l,row.centers[i]) || l.h<.013*h ||
                std::abs(l.y+l.h*.5-row.y)>.010*h) continue;
            if (candidate[i]) duplicate[i]=true;
            candidate[i]=&l;
        }
        for (int j=0;j<n;++j) {
            int i=columns[j];
            if (duplicate[i] || !candidate[i]) continue;
            auto key=voteKey(candidate[i]->text);
            if (key.size()<2 || key.size()>16 ||
                std::none_of(key.begin(),key.end(),[](wchar_t c){return c>=0x3400 && c<=0x9fff;})) continue;
            auto& history=votes[i];
            auto match=std::find_if(history.begin(),history.end(),[&](Vote const& v){return v.key==key;});
            if (match==history.end()) {
                history.push_back({std::move(key),*candidate[i],1});
                continue;
            }
            ++match->count;
            int others=0;
            for (auto const& v:history) if (v.key!=key) others+=v.count;
            if (match->count<2 || match->count<=others) continue;
            lines.push_back(match->box);
            done[i]=true;
        }
    };
    observe(50,-1);
    observe(75,-1);
    // A neighbouring text strip can suppress a short heading or change the
    // segmentation of mixed Latin/Han text. Retry one unresolved slot at a
    // time, round-robin within the same bounded deadline. No repeated scales.
    for (int scale:{100,60,125,80,120,105,110,45,115,135})
        for (int i=0;i<row.count;++i)
            if (!done[i]) observe(scale,i);
}

enum class Ending { Plain, Detached, Exclamation };

// Inspect the last isolated ink component, including a margin in case
// the page-level OCR box omitted the final symbol.
Ending ending(Buffer const& pixels, int w, int h, TextBox const& l) {
    auto p=pixels.data();
    int top=std::max(0,l.y-l.h/6), bottom=std::min(h,l.y+l.h+l.h/6);
    auto ink=[&](int x,int y) {
        auto c=p+(y*w+x)*4;
        return c[2]>155 && c[1]>145 && c[0]>100;
    };
    auto active=[&](int x) {
        int n=0;
        for (int y=top;y<bottom;++y) if (ink(x,y) && ++n>=2) return true;
        return false;
    };
    int x=std::min(w-1,l.x+l.w+l.h*2/3);
    while (x>l.x && !active(x)) --x;
    if (x<l.x+l.w-l.h/2) return Ending::Plain;
    int right=x;
    while (x>l.x && active(x)) --x;
    int left=x+1;
    if (right-left+1>l.h*.29) return Ending::Plain;
    while (x>l.x && !active(x)) --x;
    if (left-x<l.h*.16) return Ending::Plain;
    int start[2]{},length[2]{},parts=0;
    bool previous=false;
    for (int y=top;y<bottom;++y) {
        int n=0;
        for (int j=left;j<=right;++j) if (ink(j,y)) ++n;
        bool on=n>=2;
        if (on && !previous) {
            if (parts==2) return Ending::Detached;
            start[parts++]=y;
        }
        if (on) ++length[parts-1];
        previous=on;
    }
    if (parts==2 && length[0]>=.32*l.h && length[0]<=.82*l.h &&
        length[1]>=.045*l.h && length[1]<=.28*l.h &&
        start[1]-start[0]-length[0]>=.035*l.h &&
        start[1]-start[0]-length[0]<=.32*l.h) return Ending::Exclamation;
    return Ending::Detached;
}

std::wstring compact(std::wstring text) {
    text.erase(std::remove_if(text.begin(),text.end(),[](wchar_t c){
        return c==L' ' || c==0x3000;
    }),text.end());
    std::replace(text.begin(),text.end(),wchar_t(0xff01),L'!');
    return text;
}

// Never infer a distinct card from discarded punctuation. The word stem
// must match and two independent same-frame scales must read the marker.
bool checkEnding(OcrEngine const& engine, Buffer const& image, int w, int h,
                 TextBox& line, int cx, ULONGLONG deadline) {
    auto text=compact(line.text);
    if (text.empty()) return true;
    auto han=[](wchar_t c){return c>=0x3400 && c<=0x9fff;};
    bool suffix=!han(text.back());
    auto stem=text.substr(0,text.size()-(suffix?1:0));
    if (stem.size()<2 || !std::all_of(stem.begin(),stem.end(),han)) return true;
    auto mark=ending(image,w,h,line);
    if (mark==Ending::Plain && text.back()!=L'!') {
        // A trailing question mark or other punctuation is not evidence
        // for the plain spelling, even if downstream tokenization drops it.
        WORD type=0;
        if (suffix && GetStringTypeW(CT_CTYPE1,&text.back(),1,&type) && (type&C1_PUNCT))
            return false;
        return true;
    }
    if (mark==Ending::Detached) return false;
    if (mark==Ending::Exclamation && text.back()==L'!') return true;
    int width=2*int(.1415*h), height=2*int(.027*h);
    int left=cx-width/2, top=line.y+line.h/2-height/2;
    if (left<0 || top<0 || left+width>w || top+height>h) return false;
    Buffer strip(width*height*4);
    strip.Length(strip.Capacity());
    auto src=image.data(),dst=strip.data();
    for (int y=0;y<height;++y)
        memcpy(dst+y*width*4,src+((y+top)*w+left)*4,width*4);
    int votes=0;
    for (int percent : {100,75,50}) {
        int ow=width*percent/100,oh=height*percent/100;
        auto input=percent==100 ? strip : resizePixels(strip,width,height,ow,oh);
        auto part=boxes(readText(engine,input,ow,oh,deadline),width,height,ow,oh);
        if (part.size()!=1) continue;
        auto const& hit=part.front();
        if (std::abs(hit.x+hit.w*.5-width*.5)>.03*h ||
            std::abs(hit.y+hit.h*.5-height*.5)>.014*h) continue;
        auto word=compact(hit.text);
        if (word==stem) return false;
        if (word.size()!=stem.size()+1 || word.back()!=L'!') continue;
        if (word.compare(0,stem.size(),stem)!=0) return false;
        if (++votes==2) {
            line.text=hit.text;
            return true;
        }
    }
    return false;
}

Panels seededRow(Buffer const& image, int w, int h, std::vector<TextBox> const& lines, int count) {
    Panels seeded;
    for (int i=0;i<count;++i)
        seeded.row.centers[i]=int(std::round(w*.5+(i-(count-1)*.5)*h*.34));
    std::array<int,4> hitY{};
    int found=0, ySum=0, yMin=h, yMax=0;
    for (int i=0;i<count;++i) {
        int cx=seeded.row.centers[i];
        int bestY=-1;
        for (auto const& l:lines) {
            int ly=l.y+l.h/2;
            if (ly<.385*h || ly>.435*h || l.h<.011*h || l.h>.037*h ||
                l.w<.026*h || l.w>.28*h || std::abs(l.x+l.w*.5-cx)>=.033*h) continue;
            if (bestY>=0) return {};
            bestY=ly;
        }
        if (bestY>=0) {
            hitY[i]=bestY; ++found; ySum+=bestY;
            yMin=std::min(yMin,bestY); yMax=std::max(yMax,bestY);
        }
    }
    if (found<count-1 || found>=count || yMax-yMin>.014*h) return {};
    int cy=ySum/found, half=int(.016*h), radius=int(.11*h), step=std::max(1,h/720);
    auto p=image.data();
    int missing=0;
    for (int i=0;i<count;++i) {
        if (hitY[i]) { seeded.visible[i]=true; continue; }
        int cx=seeded.row.centers[i], dark=0, ink=0, blank=0, n=0;
        if (cx-radius<0 || cx+radius>=w || cy-half<0 || cy+half>=h) return {};
        int first=radius, last=-radius;
        for (int y=cy-half;y<=cy+half;y+=step) {
            for (int dx=-radius;dx<=radius;dx+=step) {
                auto c=p+(y*w+cx+dx)*4;
                ++n;
                if (c[0]+c[1]+c[2]<16) ++blank;
                else if (c[0]<110 && c[1]<95 && c[2]<85) ++dark;
                else if (c[2]>150 && c[1]>140 && c[0]>95) {
                    ++ink; first=std::min(first,dx); last=std::max(last,dx);
                }
            }
        }
        if (blank>.18*n || dark<.20*n || ink<=.012*n || ink>=.36*n ||
            last-first<=.024*h || std::abs(last+first)>=.048*h) return {};
        seeded.visible[i]=true;
        ++missing;
    }
    if (missing!=1) return {};
    seeded.row.count=count;
    seeded.row.y=cy;
    return seeded;
}

void recoverTitles(OcrEngine const& engine, Buffer const& image, int w, int h,
                   std::vector<TextBox>& lines, ULONGLONG deadline, Panels panels) {
    if (h<1500 || w<h*1.5 || w>h*2.5 || GetTickCount64()+600>=deadline) return;
    if (!panels.row.count) {
        auto three=findTitles(image,w,h,3), four=findTitles(image,w,h,4);
        if (bool(three.count)!=bool(four.count)) {
            panels.row=three.count ? three : four;
            panels.visible.fill(true);
        } else if (!three.count && !four.count) {
            auto s3=seededRow(image,w,h,lines,3), s4=seededRow(image,w,h,lines,4);
            if (bool(s3.row.count)==bool(s4.row.count)) return;
            panels=s3.row.count ? s3 : s4;
        } else return;
    }
    auto const& row=panels.row;
    auto budget=std::min(deadline,GetTickCount64()+350);
    try { fillTitles(engine,image,w,h,lines,budget,panels); }
    catch (hresult_error const&) {}
    catch (const wchar_t*) {} // Check punctuation even if a later column timed out.
    for (auto& line:lines) {
        if (std::abs(line.y+line.h*.5-row.y)>.014*h ||
            line.h<.011*h || line.h>.037*h || line.w<.026*h || line.w>.28*h) continue;
        for (int i=0;i<row.count;++i) {
            if (std::abs(line.x+line.w*.5-row.centers[i])>.033*h) continue;
            bool verified=false;
            try { verified=checkEnding(engine,image,w,h,line,row.centers[i],budget); }
            catch (hresult_error const&) {}
            catch (const wchar_t*) {}
            if (!verified) line.text.clear();
            break;
        }
    }
    lines.erase(std::remove_if(lines.begin(),lines.end(),[](TextBox const& b){return b.text.empty();}),lines.end());
}

// A frame-local geometry hint, never a card decision. Panel boundaries
// and title ink are separate evidence: one heading can disappear mid-roll.
Panels panelLayout(Buffer const& image,int w,int h,int count,bool dim=false) {
    Panels layout;
    auto p=image.data();
    int step=std::max(1,h/720), strong=0, supported=0;
    auto lum=[&](int x,int y) {
        auto c=p+(y*w+x)*4;
        return (c[0]+2*c[1]+c[2])/4;
    };
    for (int i=0;i<count;++i) {
        int cx=int(std::round(w*.5+(i-(count-1)*.5)*h*.34));
        layout.row.centers[i]=cx;
        int edges=0;
        for (int sign:{-1,1}) {
            int best=0;
            for (int d=int(.118*h);d<.143*h;d+=step) {
                int n=0,x=cx+sign*d;
                for (int y=int(.26*h);y<.56*h;y+=h/80) {
                    int inner=lum(x-sign*(h/100),y);
                    if (inner<64 && lum(x,y)-inner>32) ++n;
                }
                best=std::max(best,n);
            }
            if (best>=8) { ++strong; ++edges; }
        }
        if (edges) ++supported;
    }
    layout.strong=strong;
    layout.supported=supported;
    if (strong<(count==4?count:count-1) || supported<count-1) return {};
    if (dim && (supported<count || strong<count+1)) return {};

    // Locate the common title baseline relative to the card panels. Require
    // non-redacted backing in each column and centered ink in all but one.
    int best=0;
    const int half=int(.016*h),radius=int(.11*h);
    // Exclude the smaller category badges below the heading. A badge can
    // stay visible while the heading itself is blank during a refresh.
    for (int cy=int(.396*h);cy<.421*h;cy+=std::max(1,half/3)) {
        int present=0, score=0, brightened=0;
        std::array<bool,4> visible{};
        for (int i=0;i<count;++i) {
            int cx=layout.row.centers[i],dark=0,ink=0,blank=0,n=0;
            int first=radius,last=-radius;
            for (int y=cy-half;y<=cy+half;y+=step) {
                for (int dx=-radius;dx<=radius;dx+=step) {
                    auto c=p+(y*w+cx+dx)*4;
                    ++n;
                    if (c[0]+c[1]+c[2]<16) ++blank;
                    else if (c[0]<110 && c[1]<95 && c[2]<85) ++dark;
                    else if (dim ? (c[2]>110 && c[1]>100 && c[0]>90) :
                                  (c[2]>160 && c[1]>150 && c[0]>100)) {
                        ++ink; first=std::min(first,dx); last=std::max(last,dx);
                    }
                }
            }
            if (dark<.50*n || blank>.18*n) {
                // A hover glow or roll effect may brighten one column while borders
                // remain intact. Allow at most one brightened column.
                if (strong>=count && supported>=count && blank<=.18*n && dark>.20*n && ++brightened<=1) {
                    if (ink>.015*n && ink<.36*n && last-first>.026*h && std::abs(last+first)<.045*h) {
                        visible[i]=true; ++present; score+=ink;
                    }
                    continue;
                }
                score=0; break;
            }
            if (ink>.015*n && ink<.36*n && last-first>.026*h && std::abs(last+first)<.045*h) {
                visible[i]=true; ++present; score+=ink;
            }
        }
        if (present>=(dim?count:count-1) && score>best) {
            best=score; layout.row.y=cy;
            layout.row.count=count; layout.visible=visible;
        }
    }
    // During a fade all headings can be dim. This fallback requires a panel
    // edge in every column and a full row of centered, non-black text.
    if (!layout.row.count && !dim && supported==count && strong>=count+1)
        return panelLayout(image,w,h,count,true);
    return layout;
}

Panels locatePanels(Buffer const& image,int w,int h) {
    if (h<640 || w<h*1.5 || w>h*2.5) return {};
    auto three=panelLayout(image,w,h,3),four=panelLayout(image,w,h,4);
    if (three.row.count && four.row.count) {
        if (three.supported==3 && three.strong>=5 && four.strong<three.strong) return three;
        if (four.supported==4 && four.strong>=7 && three.strong<four.strong) return four;
        return {};
    }
    return three.row.count ? three : four;
}

int hanLength(TextBox const& l) {
    return int(std::count_if(l.text.begin(),l.text.end(),[](wchar_t c){return c>=0x3400 && c<=0x9fff;}));
}

// Keep the original OCR collection intact. Send description boxes with a
// reversible X tag. The layout marker carries no image or recognized text.
void descriptions(OcrEngine const& engine,Buffer const& image,int w,int h,
                  std::vector<TextBox> const& lines,LineSink emit,ULONGLONG deadline,Panels const& layout) {
    if (!layout.row.count) return;
    auto const& row=layout.row;
    emit(L"",INT_MIN,0,row.count,0);
    int width=2*int(.123*h),height=int(.128*h),top=row.y+int(.045*h);
    std::array<std::vector<TextBox>,4> text;
    std::array<int,4> need{};
    int pending=0;
    auto quality=[](std::vector<TextBox> const& a) {
        int n=0;
        for (auto const& l:a) n+=hanLength(l);
        return n;
    };
    for (int i=0;i<row.count;++i) {
        if (!layout.visible[i]) continue;
        int left=row.centers[i]-width/2;
        for (auto const& l:lines) {
            if (l.x<left || l.x+l.w>left+width || l.y<top || l.y+l.h>top+height ||
                l.h<.006*h || l.h>.024*h || !hanLength(l)) continue;
            text[i].push_back(l);
        }
        if (quality(text[i])<18 || text[i].size()<2) need[pending++]=i;
    }
    if (pending && GetTickCount64()+400<deadline) {
        int rows=height*pending;
        Buffer strips(width*rows*4);
        strips.Length(strips.Capacity());
        auto src=image.data(),dst=strips.data();
        for (int j=0;j<pending;++j) {
            int left=row.centers[need[j]]-width/2;
            for (int y=0;y<height;++y)
                memcpy(dst+(j*height+y)*width*4,src+((top+y)*w+left)*4,width*4);
        }
        int ow=int(std::clamp(width,400,660)),oh=int(std::round(double(rows)*ow/width));
        auto input=ow==width ? strips : resizePixels(strips,width,rows,ow,oh);
        auto result=readText(engine,input,ow,oh,std::min(deadline,GetTickCount64()+300));
        std::array<std::vector<TextBox>,4> local;
        for (auto l:boxes(result,width,rows,ow,oh)) {
            int j=l.y/height;
            if (j>=pending || l.y+l.h>(j+1)*height || l.h<.006*h || l.h>.024*h || !hanLength(l)) continue;
            int i=need[j];
            l.x+=row.centers[i]-width/2;
            l.y+=top-height*j;
            local[i].push_back(std::move(l));
        }
        for (int i=0;i<row.count;++i)
            if (quality(local[i])>quality(text[i])) text[i]=std::move(local[i]);
    }
    for (int i=0;i<row.count;++i) {
        std::sort(text[i].begin(),text[i].end(),[](auto const& a,auto const& b){
            return a.y==b.y ? a.x<b.x : a.y<b.y;
        });
        for (auto const& l:text[i]) emit(l.text.c_str(),-1-l.x,l.y,l.w,l.h);
    }
}

// Read small lock-screen captions in isolation. Keep these alternate
// exposures out of the roster, card and inventory text collections.
void lockCaptions(OcrEngine const& engine, Buffer const& bgra,int w,int h,
                  std::vector<TextBox> const& lines,LineSink emit,ULONGLONG deadline) {
    if (h<480 || w<1.70*h || w>1.86*h || GetTickCount64()+400>=deadline) return;
    bool skin=false;
    int side=0;
    for (auto const& line : lines) {
        double x=(line.x+line.w*.5)/w, y=(line.y+line.h*.5)/h;
        if (line.x>.077*w && line.x<.13*w && y>.14 && y<.66 && line.h<.04*h) ++side;
        if (x<.40 || x>.60) continue;
        auto t=line.text;
        t.erase(std::remove(t.begin(),t.end(),L' '),t.end());
        if ((y<.31 && t.find(L"皮肤")!=std::wstring::npos) ||
            (y>.81 && y<.95 && t.find(L"技能")!=std::wstring::npos) ||
            (y>.686 && y<.725 && std::count(t.begin(),t.end(),L'0')>=4)) skin=true;
    }
    if (!skin || side<2) return;
    // The title often has three runs (skin, champion, edition).
    // Remove the runs' neighbouring glyphs before recognizing the individual captions.
    const int left=w*32/100, top=h*64/100, width=w*36/100, height=h*47/1000;
    struct Span { int x,width; };
    std::vector<Span> spans;
    auto lum=[&](int x,int y) {
        auto p=bgra.data()+((top+y)*w+left+x)*4;
        return (p[2]+2*p[1]+p[0])/4;
    };
    int last=-1;
    for(int x=0;x<width;x++) {
        int count=0;
        for(int y=height/5;y<height*4/5;y++) if(lum(x,y)>120) ++count;
        if(count<std::max(1,height/20)) continue;
        if(last<0 || x-last>std::max(3,h*45/10000)) spans.push_back({x,1});
        else spans.back().width=x+1-spans.back().x;
        last=x;
    }
    spans.erase(std::remove_if(spans.begin(),spans.end(),[&](Span s){
        return s.width<h*.042 || s.width>h*.25;
    }),spans.end());
    if(spans.empty() || spans.size()>4) return;
    constexpr int ow=560,row=84;
    bool large=h>=1700;
    int n=large?9:10;
    int oh=int(spans.size())*row*n;
    if(UINT(oh)>OcrEngine::MaxImageDimension()) return;
    Buffer composite(ow*oh*4);
    composite.Length(composite.Capacity());
    memset(composite.data(),255,composite.Length());
    for(int j=0;j<int(spans.size());++j) {
        auto s=spans[j];
        Buffer part(s.width*height*4);
        part.Length(part.Capacity());
        for(int y=0;y<height;y++)
            memcpy(part.data()+y*s.width*4,bgra.data()+((top+y)*w+left+s.x)*4,s.width*4);
        for(int k=0;k<n;k++) {
            int sh=large?44+k*4:48+(k%5)*7,sw=s.width*sh/height;
            int cols=std::max(1,int(s.width/(.0278*h)+.5)),gap=large?2+k%4:k<5?3:6;
            if(sw+gap*(cols-1)>ow) continue;
            auto scaled=resizePixels(part,s.width,height,sw,sh);
            for(int y=0;y<sh;y++)for(int x=0;x<sw;x++) {
                auto p=scaled.data()+(y*sw+x)*4;
                auto dst=composite.data()+(((j*n+k)*row+(row-sh)/2+y)*ow+(ow-sw-gap*(cols-1))/2+x+gap*std::clamp(((x+(large?0:k<5?1:-1))*cols/sw),0,cols-1))*4;
                int v=(p[2]+2*p[1]+p[0])/4;
                int ink=large?(k%3==0?v:std::clamp((v-110-(k%3)*15)*3+128,0,255)):
                    (k%2?v:std::clamp((v-136)*4+128,0,255));
                dst[0]=dst[1]=dst[2]=BYTE(255-ink);
            }
        }
    }
    auto extra=boxes(readText(engine,composite,ow,oh,deadline),ow,oh,ow,oh);
    for(auto& line:extra) {
        int i=line.y/row,j=i/n;
        if (j>=int(spans.size()) || line.y+line.h>(i+1)*row ||
            line.h<row/5 || line.text.size()>36) continue;
        auto s=spans[j];
        emit(line.text.c_str(),left+s.x,-1-top,s.width,height);
    }
}
namespace outcome {
int meaning(std::wstring const& key) {
    if (key==L"胜利" || key==L"勝利" || key==L"VICTORY") return 1;
    if (key==L"失败" || key==L"失敗" || key==L"DEFEAT") return 2;
    return 0;
}

bool button(std::wstring const& key) {
    return key==L"继续" || key==L"继续游戏" || key==L"退出游戏" ||
           key==L"返回大厅" || key==L"再来一局" || key==L"CONTINUE" ||
           key==L"EXITGAME" || key==L"RETURNTOLOBBY" || key==L"PLAYAGAIN";
}

bool titleBox(TextBox const& l,int w,int h) {
    const double y=l.y+l.h*.5;
    return std::abs(l.x+l.w*.5-w*.5)<=.105*h && y>=.255*h && y<=.60*h &&
           l.h>=.031*h && l.h<=.205*h && l.w>=1.08*l.h &&
           l.w<=(l.text.size()>2 ? 11.0 : 4.5)*l.h;
}

bool adjacent(TextBox const& a,TextBox const& b) {
    int size=std::max(a.h,b.h);
    return std::abs(a.y+.5*a.h-b.y-.5*b.h)<=.45*size &&
           std::max(a.x,b.x)-std::min(a.x+a.w,b.x+b.w)<=size;
}

// Inspect the primary boxes only. No pixel walk on a normal HUD frame.
bool needed(std::vector<TextBox> const& lines,int w,int h,bool& latin) {
    if (h<480 || w<h || w>4*h || lines.empty() || lines.size()>512) return false;
    bool action=false, large=false, complete=false;
    for (auto const& l:lines) {
        double x=std::abs(l.x+l.w*.5-w*.5), y=l.y+l.h*.5;
        if (l.h<.010*h || l.text.size()>28 || x>.15*h) continue;
        if (y>=.52*h && y<=.92*h && l.h<=.068*h && l.w<=.48*h) {
            auto label=voteKey(l.text);
            if (x<=.095*h && l.w>=1.1*l.h && button(label)) {
                action=true;
                if (label.front()<128) latin=true;
                continue;
            }
            if (label==L"继" || label==L"CONT" || label==L"CON") {
                for (auto const& b:lines) {
                    if (b.x<l.x+l.w-.05*l.h || !adjacent(l,b) ||
                        std::abs(l.h-b.h)>.30*l.h || std::abs(l.y-b.y)>.25*l.h ||
                        std::abs(l.x+b.x+b.w-w)>.19*h || b.text.size()>12) continue;
                    if (button(label+voteKey(b.text))) {
                        action=true;
                        if (label.front()<128) latin=true;
                        break;
                    }
                }
            }
        }
        if (y<.255*h || y>.60*h || l.h<.031*h || l.h>.205*h) continue;
        auto key=voteKey(l.text);
        if (std::count_if(key.begin(),key.end(),[](wchar_t c){ return c>=L'A' && c<=L'Z'; })>=3)
            latin=true;
        if (meaning(key) && titleBox(l,w,h)) { complete=true; continue; }
        if (large || key.empty() || key.size()>10 || l.h<.049*h || x>.095*h ||
            l.w<.55*l.h || l.w>std::min(.89*h,9.0*l.h) ||
            key.find_first_of(L"0123456789:：%")!=std::wstring::npos) continue;
        large=std::none_of(lines.begin(),lines.end(),[&](auto const& b) {
            return &l!=&b && adjacent(l,b);
        });
    }
    return large || (action && !complete);
}

// Read the central banner at two bounded sizes. Never infer a word from
// colour, a substring, a button, or an incomplete recognition.
void supplement(OcrEngine const& engine,Buffer const& image,int w,int h,
                LineSink emit,ULONGLONG deadline,bool latin) {
    auto now=GetTickCount64();
    if (now+500>=deadline) return;
    const auto stop=std::min(deadline-400,now+240);
    const int half=std::min(w*39/100,h*58/100), left=w/2-half, top=h*19/100;
    const int width=2*half, height=h*47/100;
    Buffer crop(width*height*4);
    crop.Length(crop.Capacity());
    for(int y=0;y<height;y++)
        memcpy(crop.data()+4*y*width,image.data()+4*((top+y)*w+left),4*width);
    unsigned seen=0;
    for (int pass=0;pass<2 && seen!=3 && GetTickCount64()+30<stop;pass++) {
        int scale=pass ? 860 : 585;
        int ow=width*scale/h, oh=height*scale/h;
        auto part=resizePixels(crop,width,height,ow,oh);
        if (pass) {
            auto p=part.data();
            // A fading banner can be much dimmer than the still-visible
            // action button. Estimate the white point inside the title band.
            int cut=125;
            if (!latin) {
                std::array<int,256> histogram{};
                int count=0;
                for (int y=oh/5;y<oh*4/5;y+=2) for (int x=ow/4;x<ow*3/4;x+=2) {
                    auto q=p+4*(y*ow+x);
                    ++histogram[(q[0]+2*q[1]+q[2])/4];
                    ++count;
                }
                int high=255;
                for (int n=0;high>0 && (n+=histogram[high])<count/40;--high) {}
                cut=std::clamp(high*2/3,63,125);
            }
            for(int i=0;i<ow*oh;i++,p+=4) {
                int lum=(p[0]+2*p[1]+p[2])/4;
                p[0]=p[1]=p[2]=BYTE(std::clamp(128+(cut-lum)*3,0,255));
            }
        }
        OcrEngine reader=engine;
        if (pass && latin) {
            try {
                auto en=OcrEngine::TryCreateFromLanguage(winrt::Windows::Globalization::Language(L"en-US"));
                if (en) reader=en;
            } catch (hresult_error const&) {} // English language packs are optional.
        }
        auto local=boxes(readText(reader,part,ow,oh,stop),width,height,ow,oh);
        if (local.size()>64) continue;
        for (auto& l:local) l.text=voteKey(l.text);
        for (auto const& l:local) {
            if (l.text.empty() || l.text.size()>7) continue;
            TextBox candidate=l;
            TextBox const* second=nullptr;
            if (!meaning(candidate.text)) {
                for (auto const& b:local) {
                    if (b.x<l.x+l.w-.06*l.h || !adjacent(l,b) ||
                        std::abs(b.h-l.h)>.28*l.h || std::abs(b.y-l.y)>.25*l.h ||
                        !meaning(l.text+b.text)) continue;
                    second=&b;
                    candidate.text+=b.text;
                    candidate.w=b.x+b.w-l.x;
                    candidate.y=std::min(l.y,b.y);
                    candidate.h=std::max(l.y+l.h,b.y+b.h)-candidate.y;
                    break;
                }
            }
            int result=meaning(candidate.text);
            if (!result || (seen&result) || candidate.x<=1 || candidate.y<=1 ||
                candidate.x+candidate.w>=width-1 || candidate.y+candidate.h>=height-1) continue;
            if (std::any_of(local.begin(),local.end(),[&](auto const& b){
                return &l!=&b && second!=&b && adjacent(candidate,b);
            })) continue;
            candidate.x+=left;
            candidate.y+=top;
            if (!titleBox(candidate,w,h)) continue;
            // Both axes negative are reserved for this stream. Keep one box
            // per meaning, including an opposite reading for conflict checks.
            emit(candidate.text.c_str(),-1-candidate.x,-1-candidate.y,candidate.w,candidate.h);
            seen|=result;
        }
    }
}
}

void recognize(Buffer const& bgra, int w, int h, LineSink emit, ULONGLONG deadline) {
    auto p = bgra.data();
    auto n = bgra.Length();
    DWORD initial = 0;
    memcpy(&initial,p,4);
    DWORD i=4;
    for (;i<n;i+=4) {
        DWORD value;
        memcpy(&value,p+i,4);
        if ((value^initial)&0xffffff) break;
    }
    require(i<n,L"画面为空或纯色，请检查窗口状态和捕获权限。");
    auto engine = chinese();
    auto maxSize = OcrEngine::MaxImageDimension();
    require(UINT(std::max(w,h)) <= maxSize,L"图片超出系统 OCR 分辨率上限。");
    // At 720p, labels can be only 10-14 pixels tall. Leave short, tightly
    // cropped labels at native resolution for more accurate bounding boxes.
    int factor = w <= 1366 && h >= 300 && h <= 800 && UINT(std::max(w,h)*2) <= maxSize ? 2 : 1;
    int ow = w*factor, oh = h*factor;
    auto result = readText(engine,factor==1 ? bgra : resizePixels(bgra,w,h,ow,oh),ow,oh,deadline);
    if (factor > 1 && result.Lines().Size() == 0) {
        ow = w; oh = h;
        result = readText(engine,bgra,w,h,deadline);
    }
    // The Windows layout detector can return no lines at either 1x or 2x.
    // Retry an empty frame once at a different scale, capped at 1080p.
    if (result.Lines().Size()==0 && w>=640 && h>=320 && GetTickCount64()+400 < deadline) {
        double scale = std::min(1920.0/w,1080.0/h);
        if (std::abs(scale-1.0)<0.05 || std::abs(scale-factor)<0.05) scale *= 0.8;
        ow = int(std::round(w*scale)); oh = int(std::round(h*scale));
        if (UINT(std::max(ow,oh))<=maxSize)
            result = readText(engine,resizePixels(bgra,w,h,ow,oh),ow,oh,deadline);
    }
    auto lines=boxes(result,w,h,ow,oh);
    auto layout=locatePanels(bgra,w,h);
    bool retryOutcome=false, latin=false;
    try { retryOutcome=!layout.row.count && outcome::needed(lines,w,h,latin); }
    catch (...) {} // This optional path must never invalidate the main recognition.
    try { recoverTitles(engine,bgra,w,h,lines,deadline,layout); }
    catch (hresult_error const&) {} // Preserve the main pass when refinement is unavailable.
    catch (const wchar_t*) {} // A local OCR timeout only drops the supplemental row.
    try { sideLabels(engine,bgra,w,h,lines,deadline); }
    catch (hresult_error const&) {} // Optional refinement must not discard a valid main pass.
    for (auto const& line:lines) emit(line.text.c_str(),line.x,line.y,line.w,line.h);
    try { if(!layout.row.count) lockCaptions(engine,bgra,w,h,lines,emit,deadline); }
    catch (hresult_error const&) {}
    catch (const wchar_t*) {}
    try { descriptions(engine,bgra,w,h,lines,emit,deadline,layout); }
    catch (hresult_error const&) {}
    catch (const wchar_t*) {} // Optional description OCR never invalidates titles.
    if (retryOutcome) {
        try { outcome::supplement(engine,bgra,w,h,emit,deadline,latin); }
        catch (...) {} // Keep all original lines on timeout or unavailable refinement.
    }
}
std::wstring diagnostics() {
    std::wstring s;
    try { s = GraphicsCaptureSession::IsSupported() ? L"WGC 可用" : L"WGC 不支持"; }
    catch (...) { s=L"WGC 不可用"; }
    try { Gpu gpu; s+=L" · D3D11 硬件可用"; }
    catch (...) { s+=L" · D3D11 硬件不可用"; }
    try {
        auto engine = chinese();
        s+=L" · OCR ";
        s+=engine.RecognizerLanguage().LanguageTag().c_str();
    } catch (...) { s+=L" · 简体中文 OCR 不可用"; }
    return s;
}
}

extern "C" __declspec(dllexport) int __stdcall HexBorderMode(int mode) noexcept {
    return border::select(mode,border::enqueue);
}

extern "C" __declspec(dllexport) int __cdecl HexReadV2(
    int mode, HWND hwnd, DWORD pid, DWORD tid, BYTE* bytes, DWORD length,
    ULONGLONG deadline, LineSink emit, BenchSink bench, int* width, int* height, wchar_t* message, int capacity) noexcept {
    if (!message || capacity < 2 || !width || !height || !emit) return 0;
    *width=*height=0;
    message[0]=0;
    auto stage = L"Windows 运行时初始化";
    try {
        Apartment apartment;
        checkTime(deadline);
        if (mode == 0) {
            wcsncpy_s(message,capacity,diagnostics().c_str(),_TRUNCATE);
            return 1;
        }
        require(mode==1 || mode==2,L"请求无效。");
        stage = mode==1 ? L"GPU 窗口捕获" : L"图片解码";
        Target target{hwnd,pid,tid};
        auto data = mode==1 ? capture(target,*width,*height,deadline) : decode(bytes,length,*width,*height);
        stage = L"中文 OCR";
        recognize(data,*width,*height,emit,deadline);
        if (mode==1) target.verify();
        checkTime(deadline);
        // The original, tightly packed client pixels are valid only until return.
        if (bench) bench(data.data(),*width,*height,*width*4);
        if (mode==1) target.verify();
        checkTime(deadline);
        return 1;
    } catch (const wchar_t* error) {
        wcsncpy_s(message,capacity,error,_TRUNCATE);
    } catch (hresult_error const& ex) {
        auto code = static_cast<unsigned>(ex.code().value);
        _snwprintf_s(message,capacity,_TRUNCATE,L"%s失败 (0x%08X)%s",stage,code,
            code==E_ACCESSDENIED ? L"，请检查系统权限或改用手动查询。" : L"。");
    } catch (...) {
        _snwprintf_s(message,capacity,_TRUNCATE,L"%s失败。",stage);
    }
    return 0;
}
