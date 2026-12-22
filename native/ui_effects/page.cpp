// SPDX-License-Identifier: MPL-2.0
// A single, non-interactive outgoing page. The incoming page, focus and hit tests
// stay in WPF. No child window, screen capture or mouse hook.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <dcomp.h>
#include <dcompanimation.h>
#include <wrl/client.h>
#include <memory>
#include <new>
#include <cmath>

using Microsoft::WRL::ComPtr;
#define API extern "C" __declspec(dllexport)
#define CHECK(expr) do { HRESULT hr_ = (expr); if (FAILED(hr_)) return hr_; } while (false)

namespace {
struct Pose { float opacity, scale, offset; };
struct Page {
    ComPtr<ID3D11Device> gpu;
    ComPtr<ID3D11DeviceContext> context;
    ComPtr<IDXGIFactory2> factory;
    ComPtr<IDCompositionDevice> compositor;
    ComPtr<IDCompositionTarget> target;
    ComPtr<IDXGISwapChain1> chain;
    UINT width = 0, height = 0;

    HRESULT init() {
        CHECK(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr,
            D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION, &gpu, nullptr, &context));
        ComPtr<IDXGIDevice> dxgi;
        CHECK(gpu.As(&dxgi));
        ComPtr<IDXGIAdapter> adapter;
        CHECK(dxgi->GetAdapter(&adapter));
        CHECK(adapter->GetParent(IID_PPV_ARGS(&factory)));
        return DCompositionCreateDevice(dxgi.Get(), IID_PPV_ARGS(&compositor));
    }

    HRESULT attach(HWND window) {
        if (!window || target || GetWindowThreadProcessId(window, nullptr) != GetCurrentThreadId()) return E_INVALIDARG;
        return compositor->CreateTargetForHwnd(window, TRUE, &target);
    }

    HRESULT curve(const Pose* poses, UINT count, float Pose::*field, IDCompositionAnimation** result) {
        ComPtr<IDCompositionAnimation> animation;
        CHECK(compositor->CreateAnimation(&animation));
        for (UINT i = 0; i + 1 < count; ++i) {
            float value = poses[i].*field, next = poses[i+1].*field;
            if (!std::isfinite(value) || !std::isfinite(next)) return E_INVALIDARG;
            CHECK(animation->AddCubic(i / 120.0, value, (next - value) * 120.f, 0.f, 0.f));
        }
        CHECK(animation->End((count-1) / 120.0, poses[count-1].*field));
        *result = animation.Detach();
        return S_OK;
    }

    HRESULT show(const BYTE* pixels, UINT w, UINT h, float x, float y, const Pose* poses, UINT count) {
        if (!chain || width != w || height != h) {
            DXGI_SWAP_CHAIN_DESC1 desc{};
            desc.Width = w; desc.Height = h;
            desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
            desc.SampleDesc.Count = 1;
            desc.BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
            desc.BufferCount = 2;
            desc.SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
            desc.Scaling = DXGI_SCALING_STRETCH;
            desc.AlphaMode = DXGI_ALPHA_MODE_PREMULTIPLIED;
            CHECK(factory->CreateSwapChainForComposition(gpu.Get(), &desc, nullptr, chain.ReleaseAndGetAddressOf()));
            width = w; height = h;
        }
        ComPtr<ID3D11Texture2D> frame;
        CHECK(chain->GetBuffer(0, IID_PPV_ARGS(&frame)));
        context->UpdateSubresource(frame.Get(), 0, nullptr, pixels, w*4, 0);
        CHECK(chain->Present(0, DXGI_PRESENT_DO_NOT_WAIT));

        ComPtr<IDCompositionVisual> clip, image;
        CHECK(compositor->CreateVisual(&clip));
        CHECK(compositor->CreateVisual(&image));
        CHECK(clip->SetOffsetX(x));
        CHECK(clip->SetOffsetY(y));
        const D2D_RECT_F bounds{0.f, 0.f, float(w), float(h)};
        CHECK(clip->SetClip(bounds));
        CHECK(image->SetContent(chain.Get()));
        ComPtr<IDCompositionAnimation> opacity, scale, offset;
        CHECK(curve(poses, count, &Pose::opacity, &opacity));
        CHECK(curve(poses, count, &Pose::scale, &scale));
        CHECK(curve(poses, count, &Pose::offset, &offset));
        ComPtr<IDCompositionEffectGroup> effect;
        ComPtr<IDCompositionScaleTransform> zoom;
        CHECK(compositor->CreateEffectGroup(&effect));
        CHECK(effect->SetOpacity(opacity.Get()));
        CHECK(image->SetEffect(effect.Get()));
        CHECK(compositor->CreateScaleTransform(&zoom));
        CHECK(zoom->SetCenterX(float(w)*.5f));
        CHECK(zoom->SetCenterY(float(h)*.42f));
        CHECK(zoom->SetScaleX(scale.Get()));
        CHECK(zoom->SetScaleY(scale.Get()));
        CHECK(image->SetTransform(zoom.Get()));
        CHECK(image->SetOffsetY(offset.Get()));
        CHECK(clip->AddVisual(image.Get(), FALSE, nullptr));
        CHECK(target->SetRoot(clip.Get()));
        return compositor->Commit();
    }

    HRESULT hide() {
        CHECK(target->SetRoot(nullptr));
        return compositor->Commit();
    }
};
}

API HRESULT page_prepare(Page** result) {
    if (!result) return E_POINTER;
    *result = nullptr;
    std::unique_ptr<Page> page(new(std::nothrow) Page);
    if (!page) return E_OUTOFMEMORY;
    CHECK(page->init());
    *result = page.release();
    return S_OK;
}
API HRESULT page_attach(Page* page, HWND hwnd) {
    return page ? page->attach(hwnd) : E_INVALIDARG;
}
API HRESULT page_show(Page* page, const BYTE* pixels, UINT bytes, UINT w, UINT h, float x, float y,
                      const Pose* poses, UINT count) {
    if (!page || !page->target || !pixels || !poses || count < 2 || count > 121 || !w || !h || w > 4096 || h > 4096 ||
        w*h > 4000000 || bytes != w*h*4 || !std::isfinite(x) || !std::isfinite(y)) return E_INVALIDARG;
    return page->show(pixels, w, h, x, y, poses, count);
}
API HRESULT page_hide(Page* page) { return page && page->target ? page->hide() : E_POINTER; }
API void page_destroy(Page* page) {
    if (page && page->target) page->hide();
    delete page;
}
