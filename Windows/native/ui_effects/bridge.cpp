// SPDX-License-Identifier: MPL-2.0
// Experimental single-window adapter. No swap chain, shader compiler or managed object
// is shared with the voxel renderer. This context belongs to one submission worker.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d9.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <wrl/client.h>
#include <memory>
#include <new>
#include <cstring>
#ifdef PCLLF_UI_RUNTIME
#include <d3d11_4.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#endif
#include "Fullscreen.h"
#include "Opaque.h"
#include "FrostDown.h"
#include "Blur.h"
#ifndef PCLLF_UI_RUNTIME
#include "Down.h"
#include "Up.h"
#include "Quad.h"
#include "Decor.h"
#endif
using Microsoft::WRL::ComPtr;
#define API extern "C" __declspec(dllexport)
#define CHECK(expr) do { HRESULT hr_ = (expr); if (FAILED(hr_)) return hr_; } while (false)

struct Texture {
    UINT w = 0, h = 0;
    ComPtr<ID3D11Texture2D> storage;
    ComPtr<ID3D11ShaderResourceView> input;
    ComPtr<ID3D11RenderTargetView> output;
    HRESULT init(ID3D11Device* d, UINT width, UINT height, bool renderable) {
        w = width; h = height;
        D3D11_TEXTURE2D_DESC desc = {};
        desc.Width = w; desc.Height = h;
        desc.ArraySize = desc.MipLevels = desc.SampleDesc.Count = 1;
        desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
        desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        if (renderable) desc.BindFlags |= D3D11_BIND_RENDER_TARGET;
        CHECK(d->CreateTexture2D(&desc, nullptr, &storage));
        CHECK(d->CreateShaderResourceView(storage.Get(), nullptr, &input));
        if (renderable) CHECK(d->CreateRenderTargetView(storage.Get(), nullptr, &output));
        return S_OK;
    }
};

struct SharedPlane {
    ComPtr<IDirect3DTexture9> texture;
    ComPtr<IDirect3DSurface9> surface;
    ComPtr<ID3D11Texture2D> target;
    HRESULT init(IDirect3DDevice9Ex* d9, ID3D11Device* d, UINT w, UINT h, Texture& plane, bool sampled) {
        HANDLE share = nullptr;
        CHECK(d9->CreateTexture(w, h, 1, D3DUSAGE_RENDERTARGET,
            D3DFMT_A8R8G8B8, D3DPOOL_DEFAULT, &texture, &share));
        CHECK(texture->GetSurfaceLevel(0, &surface));
        CHECK(d->OpenSharedResource(share, IID_PPV_ARGS(&target)));
        D3D11_TEXTURE2D_DESC desc{};
        target->GetDesc(&desc);
        if (desc.Format != DXGI_FORMAT_B8G8R8A8_UNORM || desc.Width != w || desc.Height != h) return E_NOTIMPL;
        plane.w = w;
        plane.h = h;
        // The caller holds both WPF back buffers. Render directly into the
        // shared textures and publish only when both planes are complete.
        CHECK(d->CreateRenderTargetView(target.Get(), nullptr, &plane.output));
        if (sampled) CHECK(d->CreateShaderResourceView(target.Get(), nullptr, &plane.input));
        return S_OK;
    }
};

struct Device {
    ComPtr<IDirect3D9Ex> api9;
    ComPtr<IDirect3DDevice9Ex> d9;
    ComPtr<ID3D11Device> d;
    ComPtr<IDXGIDevice2> timeline;
    HANDLE completed = nullptr;
    ~Device() { if (completed) CloseHandle(completed); }
    ComPtr<ID3D11DeviceContext> ctx;
    ComPtr<ID3D11VertexShader> vs;
    ComPtr<ID3D11PixelShader> opaque, down, blur;
    ComPtr<ID3D11Buffer> parameters;
    ComPtr<ID3D11Query> disjoint, begin, end;
    Texture raw, clear, frost, scratch;
#ifdef PCLLF_UI_RUNTIME
    // Two queued frames, decode, clock, dispatcher and submission. Each slot
    // stays leased until the corresponding managed frame has been released.
    Texture decoded[6];
    ComPtr<ID3D11Multithread> protection;
#endif
    SharedPlane picture, glass;
    DXGI_ADAPTER_DESC1 info{};

    HRESULT init(UINT w, UINT h, UINT fw, UINT fh, HMONITOR monitor) {
        CHECK(Direct3DCreate9Ex(D3D_SDK_VERSION, &api9));
        D3DPRESENT_PARAMETERS p{};
        p.BackBufferWidth = p.BackBufferHeight = 1;
        p.Windowed = TRUE;
        p.SwapEffect = D3DSWAPEFFECT_DISCARD;
        p.hDeviceWindow = GetDesktopWindow();
        UINT ordinal = D3DADAPTER_DEFAULT;
        if (monitor) {
            const UINT count = api9->GetAdapterCount();
            while (ordinal < count && api9->GetAdapterMonitor(ordinal) != monitor) ++ordinal;
            if (ordinal == count) return DXGI_ERROR_NOT_FOUND;
        }
        CHECK(api9->CreateDeviceEx(ordinal, D3DDEVTYPE_HAL, p.hDeviceWindow,
            D3DCREATE_HARDWARE_VERTEXPROCESSING | D3DCREATE_MULTITHREADED | D3DCREATE_FPU_PRESERVE,
            &p, nullptr, &d9));
        LUID luid{};
        CHECK(api9->GetAdapterLUID(ordinal, &luid));
        ComPtr<IDXGIFactory1> factory;
        CHECK(CreateDXGIFactory1(IID_PPV_ARGS(&factory)));
        ComPtr<IDXGIAdapter1> adapter;
        for (UINT i = 0; ; ++i) {
            CHECK(factory->EnumAdapters1(i, adapter.ReleaseAndGetAddressOf()));
            CHECK(adapter->GetDesc1(&info));
            if (info.AdapterLuid.HighPart == luid.HighPart && info.AdapterLuid.LowPart == luid.LowPart) break;
        }
        if (info.Flags & DXGI_ADAPTER_FLAG_SOFTWARE) return E_NOTIMPL;
        const D3D_FEATURE_LEVEL level = D3D_FEATURE_LEVEL_11_0;
        CHECK(D3D11CreateDevice(adapter.Get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr, D3D11_CREATE_DEVICE_BGRA_SUPPORT,
            &level, 1, D3D11_SDK_VERSION, &d, nullptr, &ctx));
#ifdef PCLLF_UI_RUNTIME
        if (SUCCEEDED(ctx.As(&protection))) protection->SetMultithreadProtected(TRUE);
#endif
        CHECK(d.As(&timeline));
        completed = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        if (!completed) return HRESULT_FROM_WIN32(GetLastError());
        CHECK(d->CreateVertexShader(code_Fullscreen, sizeof(code_Fullscreen), nullptr, &vs));
        CHECK(d->CreatePixelShader(code_Opaque, sizeof(code_Opaque), nullptr, &opaque));
        CHECK(d->CreatePixelShader(code_FrostDown, sizeof(code_FrostDown), nullptr, &down));
        CHECK(d->CreatePixelShader(code_Blur, sizeof(code_Blur), nullptr, &blur));
        D3D11_BUFFER_DESC constants{};
        constants.ByteWidth = 32;
        constants.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
        CHECK(d->CreateBuffer(&constants, nullptr, &parameters));
        // Timestamp queries are for profiling, not for synchronizing WPF. In a
        // normal session the DXGI completion event below is the only fence we need.
#ifdef PCLLF_UI_RUNTIME
        WCHAR opt[2]{};
        const bool measure = GetEnvironmentVariableW(L"PCLLF_D3D_TIMINGS", opt, 2) == 1 && opt[0] == L'1';
        if (measure)
#endif
        {
            D3D11_QUERY_DESC q{D3D11_QUERY_TIMESTAMP_DISJOINT, 0};
            CHECK(d->CreateQuery(&q, &disjoint));
            q.Query = D3D11_QUERY_TIMESTAMP;
            CHECK(d->CreateQuery(&q, &begin));
            CHECK(d->CreateQuery(&q, &end));
        }
        CHECK(raw.init(d.Get(), w, h, false));
        CHECK(scratch.init(d.Get(), fw, fh, true));
        CHECK(picture.init(d9.Get(), d.Get(), w, h, clear, false));
        CHECK(glass.init(d9.Get(), d.Get(), fw, fh, frost, true));
        ctx->VSSetShader(vs.Get(), nullptr, 0);
        ctx->PSSetConstantBuffers(0, 1, parameters.GetAddressOf());
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        return S_OK;
    }

    void draw(Texture& src, Texture& dst, ID3D11PixelShader* shader, UINT x = 0, UINT y = 0, UINT radius = 0) {
        const UINT values[8] = {src.w, src.h, dst.w, dst.h, x, y, radius, 0};
        ctx->UpdateSubresource(parameters.Get(), 0, nullptr, values, 0, 0);
        D3D11_VIEWPORT viewport{0, 0, float(dst.w), float(dst.h), 0, 1};
        ctx->RSSetViewports(1, &viewport);
        ctx->OMSetRenderTargets(1, dst.output.GetAddressOf(), nullptr);
        ctx->PSSetShader(shader, nullptr, 0);
        ctx->PSSetShaderResources(0, 1, src.input.GetAddressOf());
        ctx->Draw(3, 0);
        ID3D11ShaderResourceView* none = nullptr;
        ctx->PSSetShaderResources(0, 1, &none);
        ctx->OMSetRenderTargets(0, nullptr, nullptr);
    }

    template<class T> HRESULT wait(ID3D11Query* query, T& value, ULONGLONG deadline) {
        for (;;) {
            HRESULT hr = ctx->GetData(query, &value, sizeof(value), D3D11_ASYNC_GETDATA_DONOTFLUSH);
            if (hr != S_FALSE) return hr;
            if (GetTickCount64() >= deadline) return HRESULT_FROM_WIN32(WAIT_TIMEOUT);
            SwitchToThread();
        }
    }

    void start() {
        if (!disjoint) return;
        ctx->Begin(disjoint.Get());
        ctx->End(begin.Get());
    }
    HRESULT submit(const BYTE* pixels, UINT stride, const UINT* radii, double& gpuMs, const BYTE* reduced = nullptr, Texture* imported = nullptr) {
#ifdef PCLLF_UI_RUNTIME
        if (protection) protection->Enter();
        // MF video processing may have used the immediate context since the last frame.
        ctx->VSSetShader(vs.Get(), nullptr, 0);
        ctx->PSSetConstantBuffers(0, 1, parameters.GetAddressOf());
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
#endif
        start();
        if (!imported) ctx->UpdateSubresource(raw.storage.Get(), 0, nullptr, pixels, stride, 0);
        auto& input = imported ? *imported : raw;
        draw(input, clear, opaque.Get());
        if (reduced) ctx->UpdateSubresource(glass.target.Get(), 0, nullptr, reduced, frost.w * 4, 0);
        else draw(input, frost, down.Get());
        for (UINT i = 0; i < 3; i++) {
            draw(frost, scratch, blur.Get(), 1, 0, radii[2*i]);
            draw(scratch, frost, blur.Get(), 0, 1, radii[2*i+1]);
        }
        return finish(gpuMs);
    }
    HRESULT finish(double& gpuMs) {
        if (disjoint) {
            ctx->End(end.Get());
            ctx->End(disjoint.Get());
        }
        ctx->Flush();
#ifdef PCLLF_UI_RUNTIME
        if (protection) protection->Leave();
#endif
        // Sleep the producer until both planes finish; never spin or wait on the dispatcher.
        CHECK(timeline->EnqueueSetEvent(completed));
        if (WaitForSingleObject(completed, 2000) != WAIT_OBJECT_0) return HRESULT_FROM_WIN32(WAIT_TIMEOUT);
        gpuMs = -1.0;
        if (!disjoint) return d->GetDeviceRemovedReason();
        D3D11_QUERY_DATA_TIMESTAMP_DISJOINT frequency{};
        UINT64 a = 0, b = 0;
        const auto deadline = GetTickCount64() + 2000;
        CHECK(wait(disjoint.Get(), frequency, deadline));
        CHECK(wait(begin.Get(), a, deadline));
        CHECK(wait(end.Get(), b, deadline));
        gpuMs = frequency.Disjoint || !frequency.Frequency || b < a ? -1.0 : double(b-a)*1000.0/double(frequency.Frequency);
        return d->GetDeviceRemovedReason();
    }
};

#ifdef PCLLF_UI_RUNTIME
API HRESULT ui_video_create(UINT w, UINT h, UINT fw, UINT fh, HMONITOR monitor, Device** result) {
#else
API HRESULT ui_v1_create(UINT w, UINT h, UINT fw, UINT fh, Device** result) {
    HMONITOR monitor = nullptr;
#endif
    if (!result) return E_POINTER;
    *result = nullptr;
    if (!w || !h || w > 1920 || h > 1920 || w*h > 1920*1080 ||
        !fw || !fh || fw > 320 || fh > 240 || fw > w || fh > h) return E_INVALIDARG;
    std::unique_ptr<Device> device(new(std::nothrow) Device);
    if (!device) return E_OUTOFMEMORY;
    CHECK(device->init(w,h,fw,fh,monitor));
    *result = device.release();
    return S_OK;
}
API void ui_v1_destroy(Device** device) {
    if (device && *device) { delete *device; *device = nullptr; }
}
// Borrowed handles. WPF drops both back buffers before device teardown.
API IDirect3DSurface9* ui_v1_surface(Device* device, UINT plane) {
    if (!device || plane > 1) return nullptr;
    return plane ? device->glass.surface.Get() : device->picture.surface.Get();
}
API const WCHAR* ui_v1_adapter(Device* device) { return device ? device->info.Description : nullptr; }
API HRESULT ui_v1_submit(Device* device, const BYTE* data, UINT bytes, UINT stride,
                         const UINT* radii, UINT count, double* gpuMs) {
    if (!device || !data || !radii || count != 6 || !gpuMs || stride < device->raw.w*4 ||
        UINT64(stride)*device->raw.h > bytes) return E_INVALIDARG;
    for (UINT i = 0; i < count; i++) if (radii[i] > 32) return E_INVALIDARG;
    return device->submit(data, stride, radii, *gpuMs);
}
#ifdef PCLLF_UI_RUNTIME
// Called by the MTA reader, after MFStartup and before creating the SourceReader.
API HRESULT ui_video_manager(Device* device, IMFAttributes* attributes) {
    if (!device || !attributes || !device->protection) return E_NOTIMPL;
    ComPtr<IMFDXGIDeviceManager> manager;
    UINT token = 0;
    CHECK(MFCreateDXGIDeviceManager(&token, &manager));
    CHECK(manager->ResetDevice(device->d.Get(), token));
    return attributes->SetUnknown(MF_SOURCE_READER_D3D_MANAGER, manager.Get());
}

API HRESULT ui_video_copy(Device* device, IMFSample* sample, UINT slot, UINT w, UINT h) {
    if (!device || !sample || slot >= 6 || w != device->raw.w || h != device->raw.h) return E_INVALIDARG;
    ComPtr<IMFMediaBuffer> buffer;
    CHECK(sample->GetBufferByIndex(0, &buffer));
    ComPtr<IMFDXGIBuffer> dxgi;
    CHECK(buffer.As(&dxgi));
    ComPtr<ID3D11Texture2D> source;
    CHECK(dxgi->GetResource(IID_PPV_ARGS(&source)));
    UINT sub = 0;
    CHECK(dxgi->GetSubresourceIndex(&sub));
    ComPtr<ID3D11Device> owner;
    source->GetDevice(&owner);
    D3D11_TEXTURE2D_DESC desc{};
    source->GetDesc(&desc);
    if (owner.Get() != device->d.Get() || desc.Width < w || desc.Height < h ||
        desc.SampleDesc.Count != 1 || desc.MipLevels != 1 || sub >= desc.ArraySize ||
        (desc.Format != DXGI_FORMAT_B8G8R8A8_UNORM && desc.Format != DXGI_FORMAT_B8G8R8X8_UNORM)) return E_NOTIMPL;

    // Copy on the GPU to free the decoder sample immediately. Do not hold
    // the decoder's finite surface pool hostage to the presentation clock.
    Texture& dst = device->decoded[slot];
    if (!dst.storage) {
        D3D11_TEXTURE2D_DESC out{};
        out.Width = dst.w = w; out.Height = dst.h = h;
        out.MipLevels = out.ArraySize = out.SampleDesc.Count = 1;
        out.Format = desc.Format;
        out.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        CHECK(device->d->CreateTexture2D(&out, nullptr, &dst.storage));
        CHECK(device->d->CreateShaderResourceView(dst.storage.Get(), nullptr, &dst.input));
    }
    D3D11_TEXTURE2D_DESC actual{};
    dst.storage->GetDesc(&actual);
    if (!dst.input || actual.Format != desc.Format) return E_NOTIMPL;
    const D3D11_BOX area{0, 0, 0, w, h, 1};
    device->ctx->CopySubresourceRegion(dst.storage.Get(), 0, 0, 0, 0, source.Get(), sub, &area);
    return device->d->GetDeviceRemovedReason();
}

API HRESULT ui_video_submit(Device* device, UINT slot, const UINT* radii, UINT count, double* gpuMs) {
    if (!device || slot >= 6 || !device->decoded[slot].input || !radii || count != 6 || !gpuMs) return E_INVALIDARG;
    for (UINT i = 0; i < count; ++i) if (radii[i] > 32) return E_INVALIDARG;
    return device->submit(nullptr, 0, radii, *gpuMs, nullptr, &device->decoded[slot]);
}
#else
// Only used for the isolated correctness check, never in the timed display loop.
API HRESULT ui_v1_verify_pixels(Device* device, UINT plane, BYTE* pixels, UINT bytes) {
    if (!device || !pixels || plane > 1) return E_INVALIDARG;
    auto* source = plane ? device->glass.target.Get() : device->picture.target.Get();
    D3D11_TEXTURE2D_DESC desc{};
    source->GetDesc(&desc);
    UINT stride = desc.Width * 4;
    if (bytes != stride * desc.Height) return E_INVALIDARG;
    desc.Usage = D3D11_USAGE_STAGING;
    desc.BindFlags = desc.MiscFlags = 0;
    desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    ComPtr<ID3D11Texture2D> staging;
    CHECK(device->d->CreateTexture2D(&desc, nullptr, &staging));
    device->ctx->CopyResource(staging.Get(), source);
    D3D11_MAPPED_SUBRESOURCE mapped{};
    CHECK(device->ctx->Map(staging.Get(), 0, D3D11_MAP_READ, 0, &mapped));
    for (UINT y = 0; y < desc.Height; ++y)
        std::memcpy(pixels + size_t(y)*stride, static_cast<BYTE*>(mapped.pData) + size_t(y)*mapped.RowPitch, stride);
    device->ctx->Unmap(staging.Get(), 0);
    return S_OK;
}

// Optional benchmarking features allocated separately so the exact playback path
// pays no memory or startup cost for alternative filters and batched overlays.
struct Variants {
    Texture levels[4];
    ComPtr<ID3D11PixelShader> down, up, decor;
    ComPtr<ID3D11VertexShader> quad;
    ComPtr<ID3D11SamplerState> linear;
    ComPtr<ID3D11Buffer> instances;
    ComPtr<ID3D11ShaderResourceView> items;
    ComPtr<ID3D11BlendState> over;
    Device* owner = nullptr; // the caller holds the device for the lifetime of the benchmark
    static constexpr UINT itemBytes = 12 * sizeof(float);
    static constexpr UINT maxCount = 256;

    HRESULT init(Device* source) {
        owner = source;
        auto* d = owner->d.Get();
        UINT w = owner->frost.w, h = owner->frost.h;
        for (auto& level : levels) {
            w = (w + 1) / 2;
            h = (h + 1) / 2;
            CHECK(level.init(d, w, h, true));
        }
        CHECK(d->CreatePixelShader(code_Down, sizeof(code_Down), nullptr, &down));
        CHECK(d->CreatePixelShader(code_Up, sizeof(code_Up), nullptr, &up));
        CHECK(d->CreatePixelShader(code_Decor, sizeof(code_Decor), nullptr, &decor));
        CHECK(d->CreateVertexShader(code_Quad, sizeof(code_Quad), nullptr, &quad));
        D3D11_SAMPLER_DESC sampler{};
        sampler.Filter = D3D11_FILTER_MIN_MAG_MIP_LINEAR;
        sampler.AddressU = sampler.AddressV = sampler.AddressW = D3D11_TEXTURE_ADDRESS_CLAMP;
        sampler.ComparisonFunc = D3D11_COMPARISON_NEVER;
        sampler.MaxAnisotropy = 1;
        CHECK(d->CreateSamplerState(&sampler, &linear));
        D3D11_BUFFER_DESC buffer{};
        buffer.ByteWidth = maxCount * itemBytes;
        buffer.BindFlags = D3D11_BIND_SHADER_RESOURCE;
        buffer.MiscFlags = D3D11_RESOURCE_MISC_BUFFER_STRUCTURED;
        buffer.StructureByteStride = itemBytes;
        CHECK(d->CreateBuffer(&buffer, nullptr, &instances));
        D3D11_SHADER_RESOURCE_VIEW_DESC srv{};
        srv.ViewDimension = D3D11_SRV_DIMENSION_BUFFER;
        srv.Buffer.NumElements = maxCount;
        CHECK(d->CreateShaderResourceView(instances.Get(), &srv, &items));
        D3D11_BLEND_DESC blend{};
        auto& rt = blend.RenderTarget[0];
        rt.BlendEnable = TRUE;
        rt.SrcBlend = rt.SrcBlendAlpha = D3D11_BLEND_ONE;
        rt.DestBlend = rt.DestBlendAlpha = D3D11_BLEND_INV_SRC_ALPHA;
        rt.BlendOp = rt.BlendOpAlpha = D3D11_BLEND_OP_ADD;
        rt.RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_ALL;
        CHECK(d->CreateBlendState(&blend, &over));
        return S_OK;
    }
};

API HRESULT ui_v1_options(Device* d, Variants** result) {
    if (!result || !d) return E_INVALIDARG;
    *result = nullptr;
    std::unique_ptr<Variants> state(new(std::nothrow) Variants);
    if (!state) return E_OUTOFMEMORY;
    CHECK(state->init(d));
    *result = state.release();
    return S_OK;
}

API void ui_v1_options_release(Variants** state) {
    if (state && *state) { delete *state; *state = nullptr; }
}

API HRESULT ui_v1_filter(Variants* state, const BYTE* data, UINT bytes, UINT stride,
                         const BYTE* sample, UINT smallBytes, const UINT* radii, UINT count,
                         UINT layers, UINT offset, double* gpuMs) {
    if (!state || !data || !radii || count != 6 || !gpuMs || layers > 4 || offset > 512) return E_INVALIDARG;
    auto& d = *state->owner;
    if (stride < d.raw.w * 4 || UINT64(stride) * d.raw.h > bytes ||
        (sample && d.frost.w * d.frost.h * 4 != smallBytes)) return E_INVALIDARG;
    for (UINT i = 0; i < count; ++i) if (radii[i] > 32) return E_INVALIDARG;
    if (!layers) return d.submit(data, stride, radii, *gpuMs, sample);
    d.start();
    d.ctx->PSSetSamplers(0, 1, state->linear.GetAddressOf());
    d.ctx->UpdateSubresource(d.raw.storage.Get(), 0, nullptr, data, stride, 0);
    d.draw(d.raw, d.clear, d.opaque.Get());
    if (sample) d.ctx->UpdateSubresource(d.glass.target.Get(), 0, nullptr, sample, d.frost.w * 4, 0);
    else d.draw(d.raw, d.frost, d.down.Get());
    for (UINT i = 0; i < layers; ++i)
        d.draw(i == 0 ? d.frost : state->levels[i-1], state->levels[i], state->down.Get(), 0, 0, offset);
    for (UINT i = layers; i > 0; --i)
        d.draw(state->levels[i-1], i == 1 ? d.frost : state->levels[i-2], state->up.Get(), 0, 0, offset);
    return d.finish(*gpuMs);
}

// Ordered, premultiplied source-over. This isolated pass never touches the WPF input tree.
API HRESULT ui_v1_draw_items(Variants* state, const float* items, UINT bytes, UINT count, double* gpuMs) {
    if (!state || !items || !gpuMs || count > Variants::maxCount || bytes < count * Variants::itemBytes) return E_INVALIDARG;
    auto& d = *state->owner;
    auto* ctx = d.ctx.Get();
    d.start();
    const float transparent[4]{};
    ctx->ClearRenderTargetView(d.clear.output.Get(), transparent);
    if (count) {
        const UINT values[8] = {d.frost.w, d.frost.h, d.clear.w, d.clear.h};
        ctx->UpdateSubresource(d.parameters.Get(), 0, nullptr, values, 0, 0);
        D3D11_BOX area{0, 0, 0, count * Variants::itemBytes, 1, 1};
        ctx->UpdateSubresource(state->instances.Get(), 0, &area, items, 0, 0);
        D3D11_VIEWPORT viewport{0, 0, float(d.clear.w), float(d.clear.h), 0, 1};
        ctx->RSSetViewports(1, &viewport);
        ctx->OMSetRenderTargets(1, d.clear.output.GetAddressOf(), nullptr);
        ctx->OMSetBlendState(state->over.Get(), nullptr, 0xffffffff);
        ctx->VSSetShader(state->quad.Get(), nullptr, 0);
        ctx->VSSetConstantBuffers(0, 1, d.parameters.GetAddressOf());
        ctx->VSSetShaderResources(1, 1, state->items.GetAddressOf());
        ctx->PSSetShader(state->decor.Get(), nullptr, 0);
        ctx->PSSetSamplers(0, 1, state->linear.GetAddressOf());
        ctx->PSSetShaderResources(0, 1, d.frost.input.GetAddressOf());
        ctx->DrawInstanced(6, count, 0, 0);
        ID3D11ShaderResourceView* none = nullptr;
        ctx->PSSetShaderResources(0, 1, &none);
        ctx->VSSetShaderResources(1, 1, &none);
        ctx->VSSetShader(d.vs.Get(), nullptr, 0);
        ctx->OMSetRenderTargets(0, nullptr, nullptr);
        ctx->OMSetBlendState(nullptr, nullptr, 0xffffffff);
    }
    return d.finish(*gpuMs);
}
#endif
