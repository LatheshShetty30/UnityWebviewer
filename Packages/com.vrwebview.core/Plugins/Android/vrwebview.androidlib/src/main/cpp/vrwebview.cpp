// VR WebView render plugin.
//
// The WebView's virtual display renders into an AImageReader. On Unity's render thread each new
// AHardwareBuffer is imported (Vulkan: VkImage, GLES3: EGLImage) and copied into a texture that Unity
// owns, so Unity never holds a reference to a buffer that the producer can recycle.
//
// Synchronisation: the producer's acquire fence is waited on before the buffer is read, and the AImage
// is returned to the reader only after the GPU has finished the copy (Vulkan: Unity's safeFrameNumber,
// GLES: a sync object).

#define VK_NO_PROTOTYPES 1
#define VK_USE_PLATFORM_ANDROID_KHR 1

#include <android/hardware_buffer.h>
#include <android/log.h>
#include <android/native_window_jni.h>
#include <jni.h>
#include <media/NdkImageReader.h>
#include <poll.h>
#include <unistd.h>

#include <EGL/egl.h>
#include <EGL/eglext.h>
#include <GLES3/gl32.h>
#include <GLES2/gl2ext.h>

#include <atomic>

#include "IUnityGraphics.h"
#include "IUnityGraphicsVulkan.h"
#include "IUnityInterface.h"

#define LOGI(...) __android_log_print(ANDROID_LOG_INFO, "VrWebView", __VA_ARGS__)
#define LOGE(...) __android_log_print(ANDROID_LOG_ERROR, "VrWebView", __VA_ARGS__)

namespace {

constexpr int kMaxSessions = 8;
constexpr int kMaxImages = 5;  // reader depth
constexpr int kMaxHeld = 3;    // images awaiting GPU completion
constexpr int kCacheSize = 16; // imported buffers per session
constexpr int kOpUpdate = 0;
constexpr int kOpDestroy = 1;

struct Import {
    AHardwareBuffer* ahb;
    unsigned long long lastFrame;
    VkImage image;
    VkDeviceMemory memory;
    EGLImageKHR eglImage;
    GLuint glTex;
};

struct Held {
    AImage* image;
    unsigned long long frame; // Vulkan
    GLsync sync;              // GLES
};

struct Session {
    std::atomic<bool> inUse{false};
    std::atomic<bool> closing{false};
    std::atomic<int> pending{0};  // reader has an unconsumed buffer
    std::atomic<int> heldCount{0};
    std::atomic<int> frames{0};
    std::atomic<bool> failed{false};
    std::atomic<void*> target{nullptr};
    const char* error = "";
    AImageReader* reader = nullptr;
    ANativeWindow* window = nullptr;
    AImageReader_ImageListener listener{};
    int width = 0, height = 0;
    Import cache[kCacheSize] = {};
    Held held[kMaxHeld] = {};
};

Session g_sessions[kMaxSessions];

IUnityInterfaces* g_unity = nullptr;
IUnityGraphics* g_graphics = nullptr;
IUnityGraphicsVulkan* g_vulkan = nullptr;
UnityVulkanInstance g_vk{};
int g_eventBase = 0;

#define VK_FUNCS(X) \
    X(vkCreateImage) X(vkDestroyImage) X(vkAllocateMemory) X(vkFreeMemory) X(vkBindImageMemory) \
    X(vkCmdPipelineBarrier) X(vkCmdCopyImage) X(vkDeviceWaitIdle) X(vkGetAndroidHardwareBufferPropertiesANDROID)
#define DECLARE(name) PFN_##name p_##name = nullptr;
VK_FUNCS(DECLARE)
#undef DECLARE
bool g_vkReady = false;

PFNEGLGETNATIVECLIENTBUFFERANDROIDPROC p_eglGetNativeClientBuffer = nullptr;
PFNEGLCREATEIMAGEKHRPROC p_eglCreateImage = nullptr;
PFNEGLDESTROYIMAGEKHRPROC p_eglDestroyImage = nullptr;
PFNGLEGLIMAGETARGETTEXTURE2DOESPROC p_glEGLImageTargetTexture2D = nullptr;
PFNGLCOPYIMAGESUBDATAPROC p_glCopyImageSubData = nullptr;

bool IsVulkan() { return g_graphics && g_graphics->GetRenderer() == kUnityGfxRendererVulkan; }
bool IsGles() { return g_graphics && g_graphics->GetRenderer() == kUnityGfxRendererOpenGLES30; }

void Fail(Session& s, const char* why) {
    if (!s.failed.load()) {
        s.error = why;
        s.failed.store(true);
        LOGE("GPU path failed: %s", why);
    }
}

void InitVulkan() {
    g_vkReady = false;
    if (!IsVulkan()) return;
    g_vulkan = g_unity->Get<IUnityGraphicsVulkan>();
    if (!g_vulkan) return;
    g_vk = g_vulkan->Instance();
    if (!g_vk.device || !g_vk.getInstanceProcAddr) return;
    auto getDeviceProc = reinterpret_cast<PFN_vkGetDeviceProcAddr>(
        g_vk.getInstanceProcAddr(g_vk.instance, "vkGetDeviceProcAddr"));
    if (!getDeviceProc) return;
    bool ok = true;
#define LOAD(name) p_##name = reinterpret_cast<PFN_##name>(getDeviceProc(g_vk.device, #name)); ok = ok && p_##name;
    VK_FUNCS(LOAD)
#undef LOAD
    if (!ok) {
        LOGI("Unity's Vulkan device lacks VK_ANDROID_external_memory_android_hardware_buffer");
        return;
    }
    UnityVulkanPluginEventConfig config{};
    config.renderPassPrecondition = kUnityVulkanRenderPass_EnsureOutside;
    config.graphicsQueueAccess = kUnityVulkanGraphicsQueueAccess_DontCare;
    config.flags = kUnityVulkanEventConfigFlag_ModifiesCommandBuffersState;
    for (int i = 0; i < kMaxSessions * 2; ++i) g_vulkan->ConfigureEvent(g_eventBase + i, &config);
    g_vkReady = true;
}

bool InitGles() {
    if (p_glCopyImageSubData) return true;
    p_eglGetNativeClientBuffer = reinterpret_cast<PFNEGLGETNATIVECLIENTBUFFERANDROIDPROC>(
        eglGetProcAddress("eglGetNativeClientBufferANDROID"));
    p_eglCreateImage = reinterpret_cast<PFNEGLCREATEIMAGEKHRPROC>(eglGetProcAddress("eglCreateImageKHR"));
    p_eglDestroyImage = reinterpret_cast<PFNEGLDESTROYIMAGEKHRPROC>(eglGetProcAddress("eglDestroyImageKHR"));
    p_glEGLImageTargetTexture2D = reinterpret_cast<PFNGLEGLIMAGETARGETTEXTURE2DOESPROC>(
        eglGetProcAddress("glEGLImageTargetTexture2DOES"));
    if (!p_eglGetNativeClientBuffer || !p_eglCreateImage || !p_eglDestroyImage || !p_glEGLImageTargetTexture2D)
        return false;
    GLint major = 0, minor = 0;
    glGetIntegerv(GL_MAJOR_VERSION, &major);
    glGetIntegerv(GL_MINOR_VERSION, &minor);
    if (major < 3 || (major == 3 && minor < 2)) return false;
    p_glCopyImageSubData = reinterpret_cast<PFNGLCOPYIMAGESUBDATAPROC>(eglGetProcAddress("glCopyImageSubData"));
    return p_glCopyImageSubData != nullptr;
}

void FreeImport(Import& e) {
    if (e.image) p_vkDestroyImage(g_vk.device, e.image, nullptr);
    if (e.memory) p_vkFreeMemory(g_vk.device, e.memory, nullptr);
    if (e.glTex) glDeleteTextures(1, &e.glTex);
    if (e.eglImage) p_eglDestroyImage(eglGetCurrentDisplay(), e.eglImage);
    if (e.ahb) AHardwareBuffer_release(e.ahb);
    e = Import{};
}

void ReleaseHeld(Session& s, Held& h) {
    if (!h.image) return;
    if (h.sync) glDeleteSync(h.sync);
    AImage_delete(h.image);
    h = Held{};
    s.heldCount.fetch_sub(1);
}

// Caller guarantees the GPU is idle.
void FreeSession(Session& s) {
    for (Held& h : s.held) ReleaseHeld(s, h);
    for (Import& e : s.cache)
        if (e.ahb) FreeImport(e);
    AImageReader_delete(s.reader); // also releases the window
    s.reader = nullptr;
    s.window = nullptr;
    s.target.store(nullptr);
    s.inUse.store(false);
}

// Returns the newest image once its producer has finished writing it, or null.
AImage* AcquireImage(Session& s) {
    if (!s.pending.exchange(0)) return nullptr;
    AImage* image = nullptr;
    int fence = -1;
    media_status_t status = AImageReader_acquireLatestImageAsync(s.reader, &image, &fence);
    if (status != AMEDIA_OK || !image) {
        if (status == AMEDIA_IMGREADER_MAX_IMAGES_ACQUIRED) s.pending.store(1);
        return nullptr;
    }
    if (fence >= 0) {
        pollfd p{fence, POLLIN, 0};
        int ready = poll(&p, 1, 100);
        close(fence);
        if (ready <= 0) {
            LOGE("acquire fence timed out; frame dropped");
            AImage_delete(image);
            return nullptr;
        }
    }
    return image;
}

Held* FreeHeldSlot(Session& s) {
    for (Held& h : s.held)
        if (!h.image) return &h;
    return nullptr;
}

// Finds the cache entry for a buffer, or an empty one to fill.
Import* Lookup(Session& s, AHardwareBuffer* ahb, unsigned long long safeFrame) {
    Import* empty = nullptr;
    Import* stale = nullptr;
    for (Import& e : s.cache) {
        if (e.ahb == ahb) return &e;
        if (!e.ahb) empty = &e;
        else if (e.lastFrame <= safeFrame && (!stale || e.lastFrame < stale->lastFrame)) stale = &e;
    }
    if (empty) return empty;
    if (stale) FreeImport(*stale);
    return stale;
}

bool ImportVulkan(Import& e, AHardwareBuffer* ahb) {
    AHardwareBuffer_Desc desc{};
    AHardwareBuffer_describe(ahb, &desc);

    VkAndroidHardwareBufferFormatPropertiesANDROID format{
        VK_STRUCTURE_TYPE_ANDROID_HARDWARE_BUFFER_FORMAT_PROPERTIES_ANDROID};
    VkAndroidHardwareBufferPropertiesANDROID props{VK_STRUCTURE_TYPE_ANDROID_HARDWARE_BUFFER_PROPERTIES_ANDROID};
    props.pNext = &format;
    if (p_vkGetAndroidHardwareBufferPropertiesANDROID(g_vk.device, ahb, &props) != VK_SUCCESS) return false;
    if (format.format == VK_FORMAT_UNDEFINED || !props.memoryTypeBits) return false;

    VkExternalMemoryImageCreateInfo external{VK_STRUCTURE_TYPE_EXTERNAL_MEMORY_IMAGE_CREATE_INFO};
    external.handleTypes = VK_EXTERNAL_MEMORY_HANDLE_TYPE_ANDROID_HARDWARE_BUFFER_BIT_ANDROID;
    VkImageCreateInfo info{VK_STRUCTURE_TYPE_IMAGE_CREATE_INFO};
    info.pNext = &external;
    info.imageType = VK_IMAGE_TYPE_2D;
    info.format = format.format;
    info.extent = {desc.width, desc.height, 1};
    info.mipLevels = 1;
    info.arrayLayers = 1;
    info.samples = VK_SAMPLE_COUNT_1_BIT;
    info.tiling = VK_IMAGE_TILING_OPTIMAL;
    info.usage = VK_IMAGE_USAGE_TRANSFER_SRC_BIT;
    info.sharingMode = VK_SHARING_MODE_EXCLUSIVE;
    info.initialLayout = VK_IMAGE_LAYOUT_UNDEFINED;
    if (p_vkCreateImage(g_vk.device, &info, nullptr, &e.image) != VK_SUCCESS) return false;

    VkImportAndroidHardwareBufferInfoANDROID import{VK_STRUCTURE_TYPE_IMPORT_ANDROID_HARDWARE_BUFFER_INFO_ANDROID};
    import.buffer = ahb;
    VkMemoryDedicatedAllocateInfo dedicated{VK_STRUCTURE_TYPE_MEMORY_DEDICATED_ALLOCATE_INFO};
    dedicated.pNext = &import;
    dedicated.image = e.image;
    VkMemoryAllocateInfo alloc{VK_STRUCTURE_TYPE_MEMORY_ALLOCATE_INFO};
    alloc.pNext = &dedicated;
    alloc.allocationSize = props.allocationSize;
    alloc.memoryTypeIndex = __builtin_ctz(props.memoryTypeBits);
    if (p_vkAllocateMemory(g_vk.device, &alloc, nullptr, &e.memory) != VK_SUCCESS ||
        p_vkBindImageMemory(g_vk.device, e.image, e.memory, 0) != VK_SUCCESS)
        return false;

    AHardwareBuffer_acquire(ahb);
    e.ahb = ahb;
    return true;
}

void Barrier(VkCommandBuffer cb, VkImage image, VkImageLayout from, VkImageLayout to, uint32_t srcFamily,
             uint32_t dstFamily, VkAccessFlags srcAccess, VkAccessFlags dstAccess) {
    VkImageMemoryBarrier b{VK_STRUCTURE_TYPE_IMAGE_MEMORY_BARRIER};
    b.oldLayout = from;
    b.newLayout = to;
    b.srcQueueFamilyIndex = srcFamily;
    b.dstQueueFamilyIndex = dstFamily;
    b.srcAccessMask = srcAccess;
    b.dstAccessMask = dstAccess;
    b.image = image;
    b.subresourceRange = {VK_IMAGE_ASPECT_COLOR_BIT, 0, 1, 0, 1};
    p_vkCmdPipelineBarrier(cb, VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, VK_PIPELINE_STAGE_ALL_COMMANDS_BIT, 0, 0, nullptr,
                           0, nullptr, 1, &b);
}

void UpdateVulkan(Session& s) {
    UnityVulkanRecordingState state{};
    if (!g_vulkan->CommandRecordingState(&state, kUnityVulkanGraphicsQueueAccess_DontCare)) return;
    for (Held& h : s.held)
        if (h.image && h.frame <= state.safeFrameNumber) ReleaseHeld(s, h);

    void* target = s.target.load();
    Held* slot = FreeHeldSlot(s);
    if (!target || !slot || s.failed.load()) return;
    AImage* image = AcquireImage(s);
    if (!image) return;

    AHardwareBuffer* ahb = nullptr;
    Import* e = nullptr;
    if (AImage_getHardwareBuffer(image, &ahb) == AMEDIA_OK && ahb) e = Lookup(s, ahb, state.safeFrameNumber);
    if (!e || (!e->ahb && !ImportVulkan(*e, ahb))) {
        if (e) FreeImport(*e);
        AImage_delete(image);
        Fail(s, "could not import the hardware buffer into Vulkan");
        return;
    }

    // AccessTexture makes Unity transition its texture and track the new layout; it may record
    // commands, so the recording state is queried again afterwards.
    UnityVulkanImage dst{};
    if (!g_vulkan->AccessTexture(target, UnityVulkanWholeImage, VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL,
                                 VK_PIPELINE_STAGE_TRANSFER_BIT, VK_ACCESS_TRANSFER_WRITE_BIT,
                                 kUnityVulkanResourceAccess_PipelineBarrier, &dst) ||
        !g_vulkan->CommandRecordingState(&state, kUnityVulkanGraphicsQueueAccess_DontCare)) {
        AImage_delete(image);
        Fail(s, "could not access the Unity texture");
        return;
    }

    // Acquire from the external producer (GENERAL preserves the contents), copy, and hand back.
    Barrier(state.commandBuffer, e->image, VK_IMAGE_LAYOUT_GENERAL, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL,
            VK_QUEUE_FAMILY_EXTERNAL, g_vk.queueFamilyIndex, 0, VK_ACCESS_TRANSFER_READ_BIT);
    const uint32_t w = static_cast<uint32_t>(s.width), h = static_cast<uint32_t>(s.height);
    VkImageCopy region{};
    region.srcSubresource = {VK_IMAGE_ASPECT_COLOR_BIT, 0, 0, 1};
    region.dstSubresource = {VK_IMAGE_ASPECT_COLOR_BIT, 0, 0, 1};
    region.extent = {dst.extent.width < w ? dst.extent.width : w, dst.extent.height < h ? dst.extent.height : h, 1};
    p_vkCmdCopyImage(state.commandBuffer, e->image, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, dst.image,
                     VK_IMAGE_LAYOUT_TRANSFER_DST_OPTIMAL, 1, &region);
    Barrier(state.commandBuffer, e->image, VK_IMAGE_LAYOUT_TRANSFER_SRC_OPTIMAL, VK_IMAGE_LAYOUT_GENERAL,
            g_vk.queueFamilyIndex, VK_QUEUE_FAMILY_EXTERNAL, VK_ACCESS_TRANSFER_READ_BIT, 0);

    e->lastFrame = state.currentFrameNumber;
    *slot = Held{image, state.currentFrameNumber, nullptr};
    s.heldCount.fetch_add(1);
    s.frames.fetch_add(1);
}

bool ImportGles(Import& e, AHardwareBuffer* ahb) {
    const EGLint attributes[] = {EGL_IMAGE_PRESERVED_KHR, EGL_TRUE, EGL_NONE};
    e.eglImage = p_eglCreateImage(eglGetCurrentDisplay(), EGL_NO_CONTEXT, EGL_NATIVE_BUFFER_ANDROID,
                                  p_eglGetNativeClientBuffer(ahb), attributes);
    if (e.eglImage == EGL_NO_IMAGE_KHR) return false;
    GLint previous = 0;
    glGetIntegerv(GL_TEXTURE_BINDING_2D, &previous);
    glGenTextures(1, &e.glTex);
    glBindTexture(GL_TEXTURE_2D, e.glTex);
    p_glEGLImageTargetTexture2D(GL_TEXTURE_2D, static_cast<GLeglImageOES>(e.eglImage));
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
    glBindTexture(GL_TEXTURE_2D, previous);
    if (glGetError() != GL_NO_ERROR) return false;
    AHardwareBuffer_acquire(ahb);
    e.ahb = ahb;
    return true;
}

void UpdateGles(Session& s) {
    if (!InitGles()) {
        Fail(s, "OpenGL ES 3.2 / EGLImage support is missing");
        return;
    }
    for (Held& h : s.held) {
        if (h.image && glClientWaitSync(h.sync, GL_SYNC_FLUSH_COMMANDS_BIT, 0) != GL_TIMEOUT_EXPIRED)
            ReleaseHeld(s, h);
    }
    void* target = s.target.load();
    Held* slot = FreeHeldSlot(s);
    if (!target || !slot || s.failed.load()) return;
    AImage* image = AcquireImage(s);
    if (!image) return;

    while (glGetError() != GL_NO_ERROR) {}
    AHardwareBuffer* ahb = nullptr;
    Import* e = nullptr;
    // GL defers deletion until the GPU is done, so every cached entry is safe to evict.
    if (AImage_getHardwareBuffer(image, &ahb) == AMEDIA_OK && ahb) e = Lookup(s, ahb, ~0ULL);
    if (!e || (!e->ahb && !ImportGles(*e, ahb))) {
        if (e) FreeImport(*e);
        AImage_delete(image);
        Fail(s, "could not import the hardware buffer into OpenGL ES");
        return;
    }
    // A raw copy: no sRGB conversion, unlike a framebuffer blit.
    p_glCopyImageSubData(e->glTex, GL_TEXTURE_2D, 0, 0, 0, 0,
                         static_cast<GLuint>(reinterpret_cast<size_t>(target)), GL_TEXTURE_2D, 0, 0, 0, 0,
                         s.width, s.height, 1);
    if (glGetError() != GL_NO_ERROR) {
        AImage_delete(image);
        Fail(s, "glCopyImageSubData failed");
        return;
    }
    *slot = Held{image, 0, glFenceSync(GL_SYNC_GPU_COMMANDS_COMPLETE, 0)};
    s.heldCount.fetch_add(1);
    s.frames.fetch_add(1);
}

void UNITY_INTERFACE_API DestroyOnQueue(int, void* data) {
    p_vkDeviceWaitIdle(g_vk.device);
    FreeSession(*static_cast<Session*>(data));
}

void UNITY_INTERFACE_API OnRenderEvent(int eventId) {
    const int id = eventId - g_eventBase;
    if (id < 0 || id >= kMaxSessions * 2) return;
    Session& s = g_sessions[id / 2];
    if (!s.inUse.load()) return;
    if (id % 2 == kOpDestroy) {
        if (g_vkReady) { // flush Unity's recorded commands, wait for the GPU, then free
            g_vulkan->AccessQueue(DestroyOnQueue, eventId, &s, true);
        } else {
            if (IsGles()) glFinish();
            FreeSession(s);
        }
    } else if (!s.closing.load()) {
        if (g_vkReady) UpdateVulkan(s);
        else if (IsGles()) UpdateGles(s);
    }
}

void UNITY_INTERFACE_API OnDeviceEvent(UnityGfxDeviceEventType type) {
    if (type == kUnityGfxDeviceEventInitialize) InitVulkan();
    else if (type == kUnityGfxDeviceEventShutdown) g_vkReady = false;
}

void OnImageAvailable(void* context, AImageReader*) { static_cast<Session*>(context)->pending.store(1); }

Session* At(int slot) {
    return slot >= 0 && slot < kMaxSessions && g_sessions[slot].inUse.load() ? &g_sessions[slot] : nullptr;
}

} // namespace

extern "C" {

void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* unity) {
    g_unity = unity;
    g_graphics = unity->Get<IUnityGraphics>();
    g_eventBase = g_graphics->ReserveEventIDRange(kMaxSessions * 2);
    g_graphics->RegisterDeviceEventCallback(OnDeviceEvent);
    InitVulkan(); // loaded lazily, so the device usually exists already
}

void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginUnload() {
    if (g_graphics) g_graphics->UnregisterDeviceEventCallback(OnDeviceEvent);
}

int UNITY_INTERFACE_EXPORT vrw_supported() { return g_vkReady || IsGles() ? 1 : 0; }

// Main thread only.
int UNITY_INTERFACE_EXPORT vrw_create(int width, int height) {
    for (int i = 0; i < kMaxSessions; ++i) {
        Session& s = g_sessions[i];
        if (s.inUse.load()) continue;
        if (AImageReader_newWithUsage(width, height, AIMAGE_FORMAT_RGBA_8888,
                                      AHARDWAREBUFFER_USAGE_GPU_SAMPLED_IMAGE, kMaxImages, &s.reader) != AMEDIA_OK)
            return -1;
        s.listener = {&s, OnImageAvailable};
        if (AImageReader_getWindow(s.reader, &s.window) != AMEDIA_OK ||
            AImageReader_setImageListener(s.reader, &s.listener) != AMEDIA_OK) {
            AImageReader_delete(s.reader);
            s.reader = nullptr;
            return -1;
        }
        s.width = width;
        s.height = height;
        s.error = "";
        s.pending = 0;
        s.heldCount = 0;
        s.frames = 0;
        s.failed = false;
        s.closing = false;
        s.target = nullptr;
        s.inUse = true;
        return i;
    }
    return -1;
}

void UNITY_INTERFACE_EXPORT vrw_set_target(int slot, void* texture) {
    if (Session* s = At(slot)) s->target.store(texture);
}

// Number of frames copied so far, or -1 once the GPU path has failed.
int UNITY_INTERFACE_EXPORT vrw_status(int slot) {
    Session* s = At(slot);
    if (!s) return -1;
    return s->failed.load() ? -1 : s->frames.load();
}

int UNITY_INTERFACE_EXPORT vrw_needs_update(int slot) {
    Session* s = At(slot);
    return s && !s->closing.load() && (s->pending.load() || s->heldCount.load()) ? 1 : 0;
}

const char* UNITY_INTERFACE_EXPORT vrw_error(int slot) {
    Session* s = At(slot);
    return s ? s->error : "no session";
}

void UNITY_INTERFACE_EXPORT vrw_close(int slot) {
    if (Session* s = At(slot)) s->closing.store(true);
}

int UNITY_INTERFACE_EXPORT vrw_event_id(int slot, int destroy) {
    return g_eventBase + slot * 2 + (destroy ? kOpDestroy : kOpUpdate);
}

UnityRenderingEvent UNITY_INTERFACE_EXPORT vrw_event_func() { return OnRenderEvent; }

JNIEXPORT jobject JNICALL Java_com_vrwebview_core_WebViewHost_nativeSurface(JNIEnv* env, jclass, jint slot) {
    Session* s = At(slot);
    return s ? ANativeWindow_toSurface(env, s->window) : nullptr;
}

} // extern "C"
