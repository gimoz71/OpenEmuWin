#define _CRT_SECURE_NO_WARNINGS
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <GL/gl.h>
#include <stdint.h>
#include <stdbool.h>
#include <stdlib.h>
#include <string.h>

#define SHIM_EXPORT __declspec(dllexport)

#define RETRO_DEVICE_JOYPAD   1
#define RETRO_DEVICE_MOUSE    2
#define RETRO_DEVICE_KEYBOARD 3
#define RETRO_DEVICE_ANALOG   5
#define RETRO_DEVICE_ID_JOYPAD_MASK 256
#define RETRO_DEVICE_ID_MOUSE_X      0
#define RETRO_DEVICE_ID_MOUSE_Y      1
#define RETRO_DEVICE_ID_MOUSE_LEFT   2
#define RETRO_DEVICE_ID_MOUSE_RIGHT  3
#define RETRO_DEVICE_ID_MOUSE_WHEELUP   4
#define RETRO_DEVICE_ID_MOUSE_WHEELDOWN 5
#define RETRO_DEVICE_ID_MOUSE_MIDDLE 6
#define MAX_INPUT_PORTS 4
#define RETROK_MAX 512

#define RETRO_PIXEL_FORMAT_0RGB1555 0
#define RETRO_PIXEL_FORMAT_XRGB8888 1
#define RETRO_PIXEL_FORMAT_RGB565   2

#define RETRO_HW_CONTEXT_NONE        0
#define RETRO_HW_CONTEXT_OPENGL      1
#define RETRO_HW_CONTEXT_OPENGL_CORE 3

#define RETRO_ENV_SET_ROTATION               1
#define RETRO_ENV_GET_OVERSCAN               2
#define RETRO_ENV_GET_CAN_DUPE               3
#define RETRO_ENV_SET_MESSAGE                6
#define RETRO_ENV_GET_SYSTEM_DIRECTORY       9
#define RETRO_ENV_SET_PIXEL_FORMAT          10
#define RETRO_ENV_SET_KEYBOARD_CALLBACK          12
#define RETRO_ENV_SET_DISK_CONTROL_INTERFACE     13
#define RETRO_ENV_SET_HW_RENDER                  14
#define RETRO_ENV_GET_VARIABLE                   15
#define RETRO_ENV_SET_VARIABLES                  16
#define RETRO_ENV_GET_VARIABLE_UPDATE            17
#define RETRO_ENV_SET_SUPPORT_NO_GAME            18
#define RETRO_ENV_GET_LOG_INTERFACE              27
#define RETRO_ENV_GET_CORE_ASSETS_DIRECTORY      30
#define RETRO_ENV_GET_SAVE_DIRECTORY             31
#define RETRO_ENV_SET_SYSTEM_AV_INFO             32
#define RETRO_ENV_SET_GEOMETRY                   37
#define RETRO_ENV_GET_LIBRETRO_PATH              38
#define RETRO_ENV_GET_LED_INTERFACE              (46 | 0x10000)
#define RETRO_ENV_GET_PREFERRED_HW_RENDER        56
#define RETRO_ENV_SET_DISK_CONTROL_EXT_INTERFACE (58 | 0x10000)

#ifndef GL_BGRA_EXT
#define GL_BGRA_EXT 0x80E1
#endif
#ifndef GL_RGBA8
#define GL_RGBA8 0x8058
#endif
#ifndef GL_FRAMEBUFFER
#define GL_FRAMEBUFFER 0x8D40
#endif
#ifndef GL_READ_FRAMEBUFFER
#define GL_READ_FRAMEBUFFER 0x8CA8
#endif
#ifndef GL_READ_FRAMEBUFFER_BINDING
#define GL_READ_FRAMEBUFFER_BINDING 0x8CAA
#endif
#ifndef GL_FRAMEBUFFER_BINDING
#define GL_FRAMEBUFFER_BINDING 0x8CA6
#endif
#ifndef GL_COLOR_ATTACHMENT0
#define GL_COLOR_ATTACHMENT0 0x8CE0
#endif
#ifndef GL_RENDERBUFFER
#define GL_RENDERBUFFER 0x8D41
#endif
#ifndef GL_DEPTH24_STENCIL8
#define GL_DEPTH24_STENCIL8 0x88F0
#endif
#ifndef GL_DEPTH_STENCIL_ATTACHMENT
#define GL_DEPTH_STENCIL_ATTACHMENT 0x821A
#endif
#ifndef GL_DEPTH_ATTACHMENT
#define GL_DEPTH_ATTACHMENT 0x8D00
#endif
#ifndef GL_DEPTH_COMPONENT24
#define GL_DEPTH_COMPONENT24 0x81A6
#endif
#ifndef GL_FRAMEBUFFER_COMPLETE
#define GL_FRAMEBUFFER_COMPLETE 0x8CD5
#endif
#ifndef GL_CLAMP_TO_EDGE
#define GL_CLAMP_TO_EDGE 0x812F
#endif

#define WGL_CONTEXT_MAJOR_VERSION_ARB    0x2091
#define WGL_CONTEXT_MINOR_VERSION_ARB    0x2092
#define WGL_CONTEXT_FLAGS_ARB            0x2094
#define WGL_CONTEXT_PROFILE_MASK_ARB     0x9126
#define WGL_CONTEXT_CORE_PROFILE_BIT_ARB 0x00000001
#define WGL_CONTEXT_COMPATIBILITY_PROFILE_BIT_ARB 0x00000002

#define MAX_VARS 512
#define MAX_AUDIO_BYTES 131072
#define MAX_PATH_CHARS 1024

typedef struct {
    const char* key;
    const char* value;
} retro_variable_t;

typedef void (__cdecl *retro_keyboard_event_t)(bool down, unsigned keycode, uint32_t character, uint16_t key_modifiers);

typedef struct {
    retro_keyboard_event_t callback;
} retro_keyboard_callback_t;

typedef struct {
    void (*log)(int level, const char* fmt, ...);
} retro_log_cb_t;

typedef struct {
    const char* msg;
    unsigned frames;
} retro_message_t;

typedef struct {
    unsigned base_width;
    unsigned base_height;
    unsigned max_width;
    unsigned max_height;
    float aspect_ratio;
} retro_game_geometry_t;

typedef struct {
    double fps;
    double sample_rate;
} retro_system_timing_t;

typedef struct {
    retro_game_geometry_t geometry;
    retro_system_timing_t timing;
} retro_system_av_info_t;

typedef struct {
    const char* path;
    const void* data;
    size_t size;
    const char* meta;
} retro_game_info_t;

typedef bool (*retro_set_eject_state_t)(bool ejected);
typedef bool (*retro_get_eject_state_t)(void);
typedef unsigned (*retro_get_image_index_t)(void);
typedef bool (*retro_set_image_index_t)(unsigned index);
typedef unsigned (*retro_get_num_images_t)(void);
typedef bool (*retro_replace_image_index_t)(unsigned index, const retro_game_info_t* info);
typedef bool (*retro_add_image_index_t)(void);
typedef bool (*retro_set_initial_image_t)(unsigned index, const char* path);
typedef bool (*retro_get_image_path_t)(unsigned index, char* path, size_t len);
typedef bool (*retro_get_image_label_t)(unsigned index, char* label, size_t len);
typedef void (__cdecl *retro_set_led_state_t)(int led, int state);

typedef struct {
    retro_set_led_state_t set_led_state;
} retro_led_interface_t;

typedef struct {
    retro_set_eject_state_t set_eject_state;
    retro_get_eject_state_t get_eject_state;
    retro_get_image_index_t get_image_index;
    retro_set_image_index_t set_image_index;
    retro_get_num_images_t get_num_images;
    retro_replace_image_index_t replace_image_index;
    retro_add_image_index_t add_image_index;
} retro_disk_control_callback_t;

typedef struct {
    retro_set_eject_state_t set_eject_state;
    retro_get_eject_state_t get_eject_state;
    retro_get_image_index_t get_image_index;
    retro_set_image_index_t set_image_index;
    retro_get_num_images_t get_num_images;
    retro_replace_image_index_t replace_image_index;
    retro_add_image_index_t add_image_index;
    retro_set_initial_image_t set_initial_image;
    retro_get_image_path_t get_image_path;
    retro_get_image_label_t get_image_label;
} retro_disk_control_ext_callback_t;

typedef struct {
    unsigned context_type;
    void (*context_reset)(void);
    uintptr_t (*get_current_framebuffer)(void);
    void* (*get_proc_address)(const char* sym);
    bool depth;
    bool stencil;
    bool bottom_left_origin;
    unsigned version_major;
    unsigned version_minor;
    bool cache_context;
    void (*context_destroy)(void);
    bool debug_context;
} retro_hw_render_callback_t;

typedef struct {
    char key[128];
    char val[256];
} kv_entry_t;

typedef HGLRC (WINAPI *PFNWGLCREATECONTEXTATTRIBSARBPROC)(HDC hDC, HGLRC hShareContext, const int *attribList);
typedef void (APIENTRY *PFNGLGENFRAMEBUFFERSPROC)(GLsizei n, GLuint *framebuffers);
typedef void (APIENTRY *PFNGLDELETEFRAMEBUFFERSPROC)(GLsizei n, const GLuint *framebuffers);
typedef void (APIENTRY *PFNGLBINDFRAMEBUFFERPROC)(GLenum target, GLuint framebuffer);
typedef void (APIENTRY *PFNGLFRAMEBUFFERTEXTURE2DPROC)(GLenum target, GLenum attachment, GLenum textarget, GLuint texture, GLint level);
typedef void (APIENTRY *PFNGLGENRENDERBUFFERSPROC)(GLsizei n, GLuint *renderbuffers);
typedef void (APIENTRY *PFNGLDELETERENDERBUFFERSPROC)(GLsizei n, const GLuint *renderbuffers);
typedef void (APIENTRY *PFNGLBINDRENDERBUFFERPROC)(GLenum target, GLuint renderbuffer);
typedef void (APIENTRY *PFNGLRENDERBUFFERSTORAGEPROC)(GLenum target, GLenum internalformat, GLsizei width, GLsizei height);
typedef void (APIENTRY *PFNGLFRAMEBUFFERRENDERBUFFERPROC)(GLenum target, GLenum attachment, GLenum renderbuffertarget, GLuint renderbuffer);
typedef GLenum (APIENTRY *PFNGLCHECKFRAMEBUFFERSTATUSPROC)(GLenum target);

static struct {
    char system_dir[MAX_PATH_CHARS];
    char save_dir[MAX_PATH_CHARS];
    char core_path[MAX_PATH_CHARS];

    kv_entry_t overrides[MAX_VARS];
    int override_count;

    kv_entry_t defaults[MAX_VARS];
    int default_count;

    unsigned pixel_format;
    int rotation;

    uint8_t* video_bgra;
    int video_cap;
    int video_w;
    int video_h;
    int video_dirty;

    uint8_t audio_buf[MAX_AUDIO_BYTES];
    int audio_bytes;

    uint16_t joypad_mask[MAX_INPUT_PORTS];
    int16_t analog[MAX_INPUT_PORTS][4];
    int16_t mouse_dx[MAX_INPUT_PORTS];
    int16_t mouse_dy[MAX_INPUT_PORTS];
    uint8_t mouse_buttons[MAX_INPUT_PORTS];
    uint8_t keyboard[RETROK_MAX];
    retro_keyboard_event_t kb_cb;

    int av_dirty_mask;
    float pending_aspect;
    double pending_fps;
    double pending_sr;

    int message_dirty;
    char message_buf[512];

    int supports_no_game;
    int has_disk_control;
    int has_disk_ext;
    retro_disk_control_ext_callback_t disk_cb;

    int led_states[16];
    uint32_t led_seen_mask;

    /* Hardware OpenGL state */
    int hw_requested;
    int hw_active;
    retro_hw_render_callback_t hw_cb;
    HWND hwnd;
    HDC hdc;
    HGLRC hglrc;
    GLuint gl_fbo;
    GLuint gl_color_tex;
    GLuint gl_depth_rbo;
    int fbo_w;
    int fbo_h;

    PFNGLGENFRAMEBUFFERSPROC pglGenFramebuffers;
    PFNGLDELETEFRAMEBUFFERSPROC pglDeleteFramebuffers;
    PFNGLBINDFRAMEBUFFERPROC pglBindFramebuffer;
    PFNGLFRAMEBUFFERTEXTURE2DPROC pglFramebufferTexture2D;
    PFNGLGENRENDERBUFFERSPROC pglGenRenderbuffers;
    PFNGLDELETERENDERBUFFERSPROC pglDeleteRenderbuffers;
    PFNGLBINDRENDERBUFFERPROC pglBindRenderbuffer;
    PFNGLRENDERBUFFERSTORAGEPROC pglRenderbufferStorage;
    PFNGLFRAMEBUFFERRENDERBUFFERPROC pglFramebufferRenderbuffer;
    PFNGLCHECKFRAMEBUFFERSTATUSPROC pglCheckFramebufferStatus;
} g_shim;

static void safe_copy(char* dst, int cap, const char* src) {
    if (!dst || cap <= 0) return;
    if (!src) { dst[0] = '\0'; return; }
    strncpy(dst, src, (size_t)(cap - 1));
    dst[cap - 1] = '\0';
}

static void shim_log_cb(int level, const char* fmt, ...) {
    (void)level;
    (void)fmt;
}

static void __cdecl shim_set_led_state_cb(int led, int state) {
    if (led >= 0 && led < 16) {
        g_shim.led_states[led] = state;
        g_shim.led_seen_mask |= (1u << led);
    }
}

static const char* find_kv(const kv_entry_t* arr, int count, const char* key) {
    for (int i = 0; i < count; i++) {
        if (strcmp(arr[i].key, key) == 0)
            return arr[i].val;
    }
    return NULL;
}

static void upsert_kv(kv_entry_t* arr, int* count, const char* key, const char* val) {
    if (!key || !key[0]) return;
    for (int i = 0; i < *count; i++) {
        if (strcmp(arr[i].key, key) == 0) {
            safe_copy(arr[i].val, (int)sizeof(arr[i].val), val);
            return;
        }
    }
    if (*count < MAX_VARS) {
        safe_copy(arr[*count].key, (int)sizeof(arr[*count].key), key);
        safe_copy(arr[*count].val, (int)sizeof(arr[*count].val), val);
        (*count)++;
    }
}

static void* shim_get_gl_proc(const char* sym) {
    if (!sym) return NULL;
    void* p = (void*)wglGetProcAddress(sym);
    if (p == NULL || p == (void*)1 || p == (void*)2 || p == (void*)3 || p == (void*)(intptr_t)-1) {
        HMODULE glMod = GetModuleHandleA("opengl32.dll");
        if (glMod) p = (void*)GetProcAddress(glMod, sym);
        else p = NULL;
    }
    return p;
}

static uintptr_t __cdecl shim_hw_get_fbo(void) {
    return (uintptr_t)g_shim.gl_fbo;
}

static void* __cdecl shim_hw_get_proc(const char* sym) {
    return shim_get_gl_proc(sym);
}

static void shim_destroy_fbo(void) {
    if (g_shim.gl_depth_rbo && g_shim.pglDeleteRenderbuffers) {
        g_shim.pglDeleteRenderbuffers(1, &g_shim.gl_depth_rbo);
        g_shim.gl_depth_rbo = 0;
    }
    if (g_shim.gl_color_tex) {
        glDeleteTextures(1, &g_shim.gl_color_tex);
        g_shim.gl_color_tex = 0;
    }
    if (g_shim.gl_fbo && g_shim.pglDeleteFramebuffers) {
        g_shim.pglDeleteFramebuffers(1, &g_shim.gl_fbo);
        g_shim.gl_fbo = 0;
    }
    g_shim.fbo_w = 0;
    g_shim.fbo_h = 0;
}

static int shim_create_fbo(int w, int h) {
    if (!g_shim.pglGenFramebuffers || !g_shim.pglBindFramebuffer || !g_shim.pglFramebufferTexture2D || !g_shim.pglCheckFramebufferStatus)
        return 0;

    if (w < 64) w = 480;
    if (h < 64) h = 272;
    if (w > 4096) w = 4096;
    if (h > 4096) h = 4096;

    GLint prevDrawFbo = 0;
    glGetIntegerv(GL_FRAMEBUFFER_BINDING, &prevDrawFbo);

    shim_destroy_fbo();

    g_shim.pglGenFramebuffers(1, &g_shim.gl_fbo);
    g_shim.pglBindFramebuffer(GL_FRAMEBUFFER, g_shim.gl_fbo);

    glGenTextures(1, &g_shim.gl_color_tex);
    glBindTexture(GL_TEXTURE_2D, g_shim.gl_color_tex);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
    glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA8, w, h, 0, GL_RGBA, GL_UNSIGNED_BYTE, NULL);
    glBindTexture(GL_TEXTURE_2D, 0);

    g_shim.pglFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, g_shim.gl_color_tex, 0);

    if ((g_shim.hw_cb.depth || g_shim.hw_cb.stencil) && g_shim.pglGenRenderbuffers && g_shim.pglBindRenderbuffer &&
        g_shim.pglRenderbufferStorage && g_shim.pglFramebufferRenderbuffer) {
        g_shim.pglGenRenderbuffers(1, &g_shim.gl_depth_rbo);
        g_shim.pglBindRenderbuffer(GL_RENDERBUFFER, g_shim.gl_depth_rbo);
        if (g_shim.hw_cb.stencil) {
            g_shim.pglRenderbufferStorage(GL_RENDERBUFFER, GL_DEPTH24_STENCIL8, w, h);
            g_shim.pglFramebufferRenderbuffer(GL_FRAMEBUFFER, GL_DEPTH_STENCIL_ATTACHMENT, GL_RENDERBUFFER, g_shim.gl_depth_rbo);
        } else {
            g_shim.pglRenderbufferStorage(GL_RENDERBUFFER, GL_DEPTH_COMPONENT24, w, h);
            g_shim.pglFramebufferRenderbuffer(GL_FRAMEBUFFER, GL_DEPTH_ATTACHMENT, GL_RENDERBUFFER, g_shim.gl_depth_rbo);
        }
        g_shim.pglBindRenderbuffer(GL_RENDERBUFFER, 0);
    }

    GLenum status = g_shim.pglCheckFramebufferStatus(GL_FRAMEBUFFER);
    g_shim.pglBindFramebuffer(GL_FRAMEBUFFER, (GLuint)prevDrawFbo);

    if (status != GL_FRAMEBUFFER_COMPLETE) {
        shim_destroy_fbo();
        return 0;
    }

    g_shim.fbo_w = w;
    g_shim.fbo_h = h;
    return 1;
}

SHIM_EXPORT void __cdecl shim_hw_destroy(void) {
    if (g_shim.hw_active && g_shim.hdc && g_shim.hglrc) {
        wglMakeCurrent(g_shim.hdc, g_shim.hglrc);
        if (g_shim.hw_cb.context_destroy)
            g_shim.hw_cb.context_destroy();
        shim_destroy_fbo();
        wglMakeCurrent(NULL, NULL);
    }
    if (g_shim.hglrc) {
        wglDeleteContext(g_shim.hglrc);
        g_shim.hglrc = NULL;
    }
    if (g_shim.hdc && g_shim.hwnd) {
        ReleaseDC(g_shim.hwnd, g_shim.hdc);
        g_shim.hdc = NULL;
    }
    if (g_shim.hwnd) {
        DestroyWindow(g_shim.hwnd);
        g_shim.hwnd = NULL;
    }
    g_shim.hw_active = 0;
    g_shim.hw_requested = 0;
    memset(&g_shim.hw_cb, 0, sizeof(g_shim.hw_cb));
}

SHIM_EXPORT int __cdecl shim_hw_init(int initial_w, int initial_h) {
    if (!g_shim.hw_requested)
        return 0;

    if (g_shim.hw_active)
        shim_hw_destroy();

    HWND hwnd = CreateWindowExA(0, "STATIC", "OpenEmuGL", WS_POPUP,
                                0, 0, 16, 16, NULL, NULL, GetModuleHandleA(NULL), NULL);
    if (!hwnd)
        return -1;

    HDC hdc = GetDC(hwnd);
    if (!hdc) {
        DestroyWindow(hwnd);
        return -1;
    }

    PIXELFORMATDESCRIPTOR pfd;
    memset(&pfd, 0, sizeof(pfd));
    pfd.nSize = sizeof(pfd);
    pfd.nVersion = 1;
    pfd.dwFlags = PFD_DRAW_TO_WINDOW | PFD_SUPPORT_OPENGL | PFD_DOUBLEBUFFER;
    pfd.iPixelType = PFD_TYPE_RGBA;
    pfd.cColorBits = 32;
    pfd.cAlphaBits = 8;
    pfd.cDepthBits = 24;
    pfd.cStencilBits = 8;
    pfd.iLayerType = PFD_MAIN_PLANE;

    int pf = ChoosePixelFormat(hdc, &pfd);
    if (!pf || !SetPixelFormat(hdc, pf, &pfd)) {
        ReleaseDC(hwnd, hdc);
        DestroyWindow(hwnd);
        return -1;
    }

    HGLRC tempCtx = wglCreateContext(hdc);
    if (!tempCtx || !wglMakeCurrent(hdc, tempCtx)) {
        if (tempCtx) wglDeleteContext(tempCtx);
        ReleaseDC(hwnd, hdc);
        DestroyWindow(hwnd);
        return -1;
    }

    HGLRC finalCtx = tempCtx;
    PFNWGLCREATECONTEXTATTRIBSARBPROC createAttribs =
        (PFNWGLCREATECONTEXTATTRIBSARBPROC)wglGetProcAddress("wglCreateContextAttribsARB");
    if (createAttribs) {
        int maj = g_shim.hw_cb.version_major > 0 ? (int)g_shim.hw_cb.version_major : 3;
        int min = g_shim.hw_cb.version_major > 0 ? (int)g_shim.hw_cb.version_minor : 3;
        int prof = (g_shim.hw_cb.context_type == RETRO_HW_CONTEXT_OPENGL_CORE)
            ? WGL_CONTEXT_CORE_PROFILE_BIT_ARB
            : WGL_CONTEXT_COMPATIBILITY_PROFILE_BIT_ARB;
        int attribs[] = {
            WGL_CONTEXT_MAJOR_VERSION_ARB, maj,
            WGL_CONTEXT_MINOR_VERSION_ARB, min,
            WGL_CONTEXT_PROFILE_MASK_ARB, prof,
            0
        };
        HGLRC coreCtx = createAttribs(hdc, NULL, attribs);
        if (coreCtx) {
            if (wglMakeCurrent(hdc, coreCtx)) {
                wglDeleteContext(tempCtx);
                finalCtx = coreCtx;
            } else {
                wglDeleteContext(coreCtx);
                wglMakeCurrent(hdc, tempCtx);
            }
        }
    }

    g_shim.hwnd = hwnd;
    g_shim.hdc = hdc;
    g_shim.hglrc = finalCtx;

    g_shim.pglGenFramebuffers = (PFNGLGENFRAMEBUFFERSPROC)shim_get_gl_proc("glGenFramebuffers");
    g_shim.pglDeleteFramebuffers = (PFNGLDELETEFRAMEBUFFERSPROC)shim_get_gl_proc("glDeleteFramebuffers");
    g_shim.pglBindFramebuffer = (PFNGLBINDFRAMEBUFFERPROC)shim_get_gl_proc("glBindFramebuffer");
    g_shim.pglFramebufferTexture2D = (PFNGLFRAMEBUFFERTEXTURE2DPROC)shim_get_gl_proc("glFramebufferTexture2D");
    g_shim.pglGenRenderbuffers = (PFNGLGENRENDERBUFFERSPROC)shim_get_gl_proc("glGenRenderbuffers");
    g_shim.pglDeleteRenderbuffers = (PFNGLDELETERENDERBUFFERSPROC)shim_get_gl_proc("glDeleteRenderbuffers");
    g_shim.pglBindRenderbuffer = (PFNGLBINDRENDERBUFFERPROC)shim_get_gl_proc("glBindRenderbuffer");
    g_shim.pglRenderbufferStorage = (PFNGLRENDERBUFFERSTORAGEPROC)shim_get_gl_proc("glRenderbufferStorage");
    g_shim.pglFramebufferRenderbuffer = (PFNGLFRAMEBUFFERRENDERBUFFERPROC)shim_get_gl_proc("glFramebufferRenderbuffer");
    g_shim.pglCheckFramebufferStatus = (PFNGLCHECKFRAMEBUFFERSTATUSPROC)shim_get_gl_proc("glCheckFramebufferStatus");

    if (!shim_create_fbo(initial_w, initial_h)) {
        shim_hw_destroy();
        return -1;
    }

    g_shim.hw_active = 1;
    if (g_shim.hw_cb.context_reset)
        g_shim.hw_cb.context_reset();

    return 1;
}

static bool __cdecl shim_environment_cb(unsigned cmd, void* data) {
    switch (cmd) {
    case RETRO_ENV_SET_ROTATION:
        if (data) {
            g_shim.rotation = (*(int*)data) & 3;
            return true;
        }
        return false;

    case RETRO_ENV_GET_OVERSCAN:
        if (data) {
            *(bool*)data = false;
            return true;
        }
        return false;

    case RETRO_ENV_GET_CAN_DUPE:
        if (data) {
            *(bool*)data = true;
            return true;
        }
        return false;

    case RETRO_ENV_SET_MESSAGE:
        if (data) {
            const retro_message_t* m = (const retro_message_t*)data;
            if (m->msg && m->msg[0]) {
                safe_copy(g_shim.message_buf, (int)sizeof(g_shim.message_buf), m->msg);
                g_shim.message_dirty = 1;
            }
            return true;
        }
        return false;

    case RETRO_ENV_GET_SYSTEM_DIRECTORY:
    case RETRO_ENV_GET_CORE_ASSETS_DIRECTORY:
        if (data) {
            *(const char**)data = g_shim.system_dir;
            return true;
        }
        return false;

    case RETRO_ENV_GET_SAVE_DIRECTORY:
        if (data) {
            *(const char**)data = g_shim.save_dir;
            return true;
        }
        return false;

    case RETRO_ENV_GET_LIBRETRO_PATH:
        if (data) {
            *(const char**)data = g_shim.core_path;
            return true;
        }
        return false;

    case RETRO_ENV_SET_PIXEL_FORMAT:
        if (data) {
            g_shim.pixel_format = *(unsigned*)data;
            return true;
        }
        return false;

    case RETRO_ENV_SET_KEYBOARD_CALLBACK:
        if (data) {
            const retro_keyboard_callback_t* kcb = (const retro_keyboard_callback_t*)data;
            g_shim.kb_cb = kcb->callback;
            return true;
        }
        return false;

    case RETRO_ENV_SET_SUPPORT_NO_GAME:
        if (data) {
            g_shim.supports_no_game = *(bool*)data ? 1 : 0;
            return true;
        }
        return false;

    case RETRO_ENV_SET_DISK_CONTROL_INTERFACE:
        if (data) {
            const retro_disk_control_callback_t* dcb = (const retro_disk_control_callback_t*)data;
            memset(&g_shim.disk_cb, 0, sizeof(g_shim.disk_cb));
            memcpy(&g_shim.disk_cb, dcb, sizeof(retro_disk_control_callback_t));
            g_shim.has_disk_control = 1;
            g_shim.has_disk_ext = 0;
            return true;
        }
        memset(&g_shim.disk_cb, 0, sizeof(g_shim.disk_cb));
        g_shim.has_disk_control = 0;
        g_shim.has_disk_ext = 0;
        return true;

    case RETRO_ENV_SET_DISK_CONTROL_EXT_INTERFACE:
        if (data) {
            const retro_disk_control_ext_callback_t* dcb = (const retro_disk_control_ext_callback_t*)data;
            memcpy(&g_shim.disk_cb, dcb, sizeof(retro_disk_control_ext_callback_t));
            g_shim.has_disk_control = 1;
            g_shim.has_disk_ext = 1;
            return true;
        }
        memset(&g_shim.disk_cb, 0, sizeof(g_shim.disk_cb));
        g_shim.has_disk_control = 0;
        g_shim.has_disk_ext = 0;
        return true;

    case RETRO_ENV_GET_PREFERRED_HW_RENDER:
        if (data) {
            *(unsigned*)data = RETRO_HW_CONTEXT_OPENGL;
            return true;
        }
        return false;

    case RETRO_ENV_SET_HW_RENDER:
        if (data) {
            retro_hw_render_callback_t* cb = (retro_hw_render_callback_t*)data;
            if (cb->context_type == RETRO_HW_CONTEXT_OPENGL || cb->context_type == RETRO_HW_CONTEXT_OPENGL_CORE) {
                memcpy(&g_shim.hw_cb, cb, sizeof(g_shim.hw_cb));
                g_shim.hw_requested = 1;
                cb->get_current_framebuffer = shim_hw_get_fbo;
                cb->get_proc_address = shim_hw_get_proc;
                return true;
            }
        }
        return false;

    case RETRO_ENV_GET_LOG_INTERFACE:
        if (data) {
            ((retro_log_cb_t*)data)->log = shim_log_cb;
            return true;
        }
        return false;

    case RETRO_ENV_GET_LED_INTERFACE:
    case 46:
        if (data) {
            ((retro_led_interface_t*)data)->set_led_state = shim_set_led_state_cb;
            return true;
        }
        return false;

    case RETRO_ENV_GET_VARIABLE_UPDATE:
        if (data) {
            *(bool*)data = false;
            return true;
        }
        return false;

    case RETRO_ENV_SET_VARIABLES:
        if (data) {
            const retro_variable_t* vars = (const retro_variable_t*)data;
            for (int i = 0; i < 2048 && vars[i].key != NULL; i++) {
                const char* raw = vars[i].value;
                if (!raw) continue;
                const char* semi = strchr(raw, ';');
                if (!semi) continue;
                semi++;
                while (*semi == ' ' || *semi == '\t') semi++;
                const char* pipe = strchr(semi, '|');
                size_t len = pipe ? (size_t)(pipe - semi) : strlen(semi);
                while (len > 0 && (semi[len - 1] == ' ' || semi[len - 1] == '\t')) len--;
                char defval[256];
                if (len >= sizeof(defval)) len = sizeof(defval) - 1;
                memcpy(defval, semi, len);
                defval[len] = '\0';
                upsert_kv(g_shim.defaults, &g_shim.default_count, vars[i].key, defval);
            }
            return true;
        }
        return false;

    case RETRO_ENV_GET_VARIABLE:
        if (data) {
            retro_variable_t* v = (retro_variable_t*)data;
            if (v->key) {
                const char* hit = find_kv(g_shim.overrides, g_shim.override_count, v->key);
                if (!hit) hit = find_kv(g_shim.defaults, g_shim.default_count, v->key);
                if (hit) {
                    v->value = hit;
                    return true;
                }
            }
            v->value = NULL;
        }
        return false;

    case RETRO_ENV_SET_GEOMETRY:
        if (data) {
            const retro_game_geometry_t* g = (const retro_game_geometry_t*)data;
            if (g->aspect_ratio > 0.1f) {
                g_shim.pending_aspect = g->aspect_ratio;
                g_shim.av_dirty_mask |= 1;
            }
            return true;
        }
        return false;

    case RETRO_ENV_SET_SYSTEM_AV_INFO:
        if (data) {
            const retro_system_av_info_t* av = (const retro_system_av_info_t*)data;
            if (av->geometry.aspect_ratio > 0.1f) {
                g_shim.pending_aspect = av->geometry.aspect_ratio;
                g_shim.av_dirty_mask |= 1;
            }
            g_shim.pending_fps = av->timing.fps;
            g_shim.pending_sr = av->timing.sample_rate;
            g_shim.av_dirty_mask |= 2;
            return true;
        }
        return false;

    default:
        return false;
    }
}

static void flip_and_opaque_bgra(uint8_t* buf, int w, int h, int flip_y) {
    size_t rowBytes = (size_t)w * 4;
    if (flip_y && h > 1) {
        for (int y = 0; y < h / 2; y++) {
            uint8_t* top = buf + (size_t)y * rowBytes;
            uint8_t* bot = buf + (size_t)(h - 1 - y) * rowBytes;
            for (int x = 0; x < w; x++) {
                int i = x * 4;
                uint8_t b = top[i], g = top[i + 1], r = top[i + 2];
                top[i]     = bot[i];
                top[i + 1] = bot[i + 1];
                top[i + 2] = bot[i + 2];
                top[i + 3] = 255;
                bot[i]     = b;
                bot[i + 1] = g;
                bot[i + 2] = r;
                bot[i + 3] = 255;
            }
        }
        if ((h & 1) != 0) {
            uint8_t* mid = buf + (size_t)(h / 2) * rowBytes;
            for (int x = 0; x < w; x++) mid[x * 4 + 3] = 255;
        }
    } else {
        size_t total = (size_t)w * (size_t)h;
        for (size_t i = 0; i < total; i++)
            buf[i * 4 + 3] = 255;
    }
}

static void __cdecl shim_video_refresh_cb(const void* data, unsigned width, unsigned height, size_t pitch) {
    if (!data || width == 0 || height == 0 || width > 4096 || height > 4096)
        return;

    int w = (int)width;
    int h = (int)height;

    if (data == (const void*)(intptr_t)-1) {
        if (!g_shim.hw_active || !g_shim.gl_fbo || !g_shim.pglBindFramebuffer)
            return;

        int readW = w <= g_shim.fbo_w ? w : g_shim.fbo_w;
        int readH = h <= g_shim.fbo_h ? h : g_shim.fbo_h;
        int req = readW * readH * 4;
        if (req <= 0) return;

        if (req > g_shim.video_cap) {
            uint8_t* grown = (uint8_t*)realloc(g_shim.video_bgra, (size_t)req);
            if (!grown) return;
            g_shim.video_bgra = grown;
            g_shim.video_cap = req;
        }

        GLint prevReadFbo = 0, prevPackAlign = 4;
        glGetIntegerv(GL_READ_FRAMEBUFFER_BINDING, &prevReadFbo);
        glGetIntegerv(GL_PACK_ALIGNMENT, &prevPackAlign);

        g_shim.pglBindFramebuffer(GL_READ_FRAMEBUFFER, g_shim.gl_fbo);
        glPixelStorei(GL_PACK_ALIGNMENT, 4);
        glReadPixels(0, 0, readW, readH, GL_BGRA_EXT, GL_UNSIGNED_BYTE, g_shim.video_bgra);

        glPixelStorei(GL_PACK_ALIGNMENT, prevPackAlign);
        g_shim.pglBindFramebuffer(GL_READ_FRAMEBUFFER, (GLuint)prevReadFbo);

        flip_and_opaque_bgra(g_shim.video_bgra, readW, readH, g_shim.hw_cb.bottom_left_origin ? 1 : 0);
        g_shim.video_w = readW;
        g_shim.video_h = readH;
        g_shim.video_dirty = 1;

        if (w != g_shim.fbo_w || h != g_shim.fbo_h)
            shim_create_fbo(w, h);
        return;
    }

    int req = w * h * 4;
    if (req > g_shim.video_cap) {
        uint8_t* grown = (uint8_t*)realloc(g_shim.video_bgra, (size_t)req);
        if (!grown) return;
        g_shim.video_bgra = grown;
        g_shim.video_cap = req;
    }

    const uint8_t* src_base = (const uint8_t*)data;
    uint8_t* dst_base = g_shim.video_bgra;

    if (g_shim.pixel_format == RETRO_PIXEL_FORMAT_XRGB8888) {
        for (int y = 0; y < h; y++) {
            const uint32_t* srow = (const uint32_t*)(src_base + (size_t)y * pitch);
            uint8_t* drow = dst_base + (size_t)y * (size_t)w * 4;
            for (int x = 0; x < w; x++) {
                uint32_t px = srow[x];
                int idx = x * 4;
                drow[idx]     = (uint8_t)(px & 0xFF);
                drow[idx + 1] = (uint8_t)((px >> 8) & 0xFF);
                drow[idx + 2] = (uint8_t)((px >> 16) & 0xFF);
                drow[idx + 3] = 255;
            }
        }
    } else if (g_shim.pixel_format == RETRO_PIXEL_FORMAT_RGB565) {
        for (int y = 0; y < h; y++) {
            const uint16_t* srow = (const uint16_t*)(src_base + (size_t)y * pitch);
            uint8_t* drow = dst_base + (size_t)y * (size_t)w * 4;
            for (int x = 0; x < w; x++) {
                uint16_t px = srow[x];
                int idx = x * 4;
                drow[idx]     = (uint8_t)((px & 0x1F) * 255 / 31);
                drow[idx + 1] = (uint8_t)(((px >> 5) & 0x3F) * 255 / 63);
                drow[idx + 2] = (uint8_t)(((px >> 11) & 0x1F) * 255 / 31);
                drow[idx + 3] = 255;
            }
        }
    } else {
        for (int y = 0; y < h; y++) {
            const uint16_t* srow = (const uint16_t*)(src_base + (size_t)y * pitch);
            uint8_t* drow = dst_base + (size_t)y * (size_t)w * 4;
            for (int x = 0; x < w; x++) {
                uint16_t px = srow[x];
                int idx = x * 4;
                drow[idx]     = (uint8_t)((px & 0x1F) * 255 / 31);
                drow[idx + 1] = (uint8_t)(((px >> 5) & 0x1F) * 255 / 31);
                drow[idx + 2] = (uint8_t)(((px >> 10) & 0x1F) * 255 / 31);
                drow[idx + 3] = 255;
            }
        }
    }

    g_shim.video_w = w;
    g_shim.video_h = h;
    g_shim.video_dirty = 1;
}

static void __cdecl shim_audio_sample_cb(int16_t left, int16_t right) {
    if (g_shim.audio_bytes + 4 <= MAX_AUDIO_BYTES) {
        int pos = g_shim.audio_bytes;
        g_shim.audio_buf[pos]     = (uint8_t)(left & 0xFF);
        g_shim.audio_buf[pos + 1] = (uint8_t)((left >> 8) & 0xFF);
        g_shim.audio_buf[pos + 2] = (uint8_t)(right & 0xFF);
        g_shim.audio_buf[pos + 3] = (uint8_t)((right >> 8) & 0xFF);
        g_shim.audio_bytes += 4;
    }
}

static size_t __cdecl shim_audio_batch_cb(const int16_t* data, size_t frames) {
    if (!data || frames == 0) return frames;
    int avail = MAX_AUDIO_BYTES - g_shim.audio_bytes;
    int req = (int)(frames * 4);
    int copy = req <= avail ? req : (avail & ~3);
    if (copy > 0) {
        memcpy(g_shim.audio_buf + g_shim.audio_bytes, data, (size_t)copy);
        g_shim.audio_bytes += copy;
    }
    return frames;
}

static void __cdecl shim_input_poll_cb(void) {
}

static int16_t __cdecl shim_input_state_cb(unsigned port, unsigned device, unsigned index, unsigned id) {
    if (device == RETRO_DEVICE_KEYBOARD) {
        return id < RETROK_MAX ? (int16_t)g_shim.keyboard[id] : 0;
    }
    if (port >= MAX_INPUT_PORTS) return 0;
    if (device == RETRO_DEVICE_JOYPAD) {
        if (id == RETRO_DEVICE_ID_JOYPAD_MASK)
            return (int16_t)g_shim.joypad_mask[port];
        return id < 16 ? (int16_t)((g_shim.joypad_mask[port] >> id) & 1) : 0;
    }
    if (device == RETRO_DEVICE_ANALOG) {
        if (index == 0) {
            if (id == 0) return g_shim.analog[port][0];
            if (id == 1) return g_shim.analog[port][1];
        } else if (index == 1) {
            if (id == 0) return g_shim.analog[port][2];
            if (id == 1) return g_shim.analog[port][3];
        }
    }
    if (device == RETRO_DEVICE_MOUSE) {
        uint8_t btns = g_shim.mouse_buttons[port];
        switch (id) {
            case RETRO_DEVICE_ID_MOUSE_X:      return g_shim.mouse_dx[port];
            case RETRO_DEVICE_ID_MOUSE_Y:      return g_shim.mouse_dy[port];
            case RETRO_DEVICE_ID_MOUSE_LEFT:   return (btns & 1) ? 1 : 0;
            case RETRO_DEVICE_ID_MOUSE_RIGHT:  return (btns & 2) ? 1 : 0;
            case RETRO_DEVICE_ID_MOUSE_MIDDLE: return (btns & 4) ? 1 : 0;
            default: return 0;
        }
    }
    return 0;
}

SHIM_EXPORT void __cdecl shim_reset(const char* system_dir, const char* save_dir, const char* core_path) {
    if (g_shim.hw_active)
        shim_hw_destroy();
    g_shim.hw_requested = 0;
    memset(&g_shim.hw_cb, 0, sizeof(g_shim.hw_cb));

    safe_copy(g_shim.system_dir, (int)sizeof(g_shim.system_dir), system_dir);
    safe_copy(g_shim.save_dir, (int)sizeof(g_shim.save_dir), save_dir);
    safe_copy(g_shim.core_path, (int)sizeof(g_shim.core_path), core_path);

    g_shim.override_count = 0;
    g_shim.default_count = 0;
    g_shim.pixel_format = RETRO_PIXEL_FORMAT_0RGB1555;
    g_shim.rotation = 0;
    g_shim.video_w = 0;
    g_shim.video_h = 0;
    g_shim.video_dirty = 0;
    g_shim.audio_bytes = 0;
    memset(g_shim.joypad_mask, 0, sizeof(g_shim.joypad_mask));
    memset(g_shim.analog, 0, sizeof(g_shim.analog));
    memset(g_shim.mouse_dx, 0, sizeof(g_shim.mouse_dx));
    memset(g_shim.mouse_dy, 0, sizeof(g_shim.mouse_dy));
    memset(g_shim.mouse_buttons, 0, sizeof(g_shim.mouse_buttons));
    memset(g_shim.keyboard, 0, sizeof(g_shim.keyboard));
    g_shim.kb_cb = NULL;
    g_shim.av_dirty_mask = 0;
    g_shim.pending_aspect = 0.0f;
    g_shim.pending_fps = 0.0;
    g_shim.pending_sr = 0.0;
    g_shim.message_dirty = 0;
    g_shim.message_buf[0] = '\0';
    g_shim.supports_no_game = 0;
    g_shim.has_disk_control = 0;
    g_shim.has_disk_ext = 0;
    memset(&g_shim.disk_cb, 0, sizeof(g_shim.disk_cb));
    memset(g_shim.led_states, 0, sizeof(g_shim.led_states));
    g_shim.led_seen_mask = 0;
}

SHIM_EXPORT void __cdecl shim_set_option(const char* key, const char* value) {
    upsert_kv(g_shim.overrides, &g_shim.override_count, key, value);
}

SHIM_EXPORT void __cdecl shim_set_input(const int16_t* joypad16, int16_t lx, int16_t ly, int16_t rx, int16_t ry) {
    uint16_t mask = 0;
    if (joypad16) {
        for (int i = 0; i < 16; i++) {
            if (joypad16[i]) mask |= (uint16_t)(1u << i);
        }
    }
    g_shim.joypad_mask[0] = mask;
    g_shim.analog[0][0] = lx;
    g_shim.analog[0][1] = ly;
    g_shim.analog[0][2] = rx;
    g_shim.analog[0][3] = ry;
}

SHIM_EXPORT void __cdecl shim_set_input_port(unsigned port, uint16_t buttons_mask, int16_t lx, int16_t ly, int16_t rx, int16_t ry) {
    if (port >= MAX_INPUT_PORTS) return;
    g_shim.joypad_mask[port] = buttons_mask;
    g_shim.analog[port][0] = lx;
    g_shim.analog[port][1] = ly;
    g_shim.analog[port][2] = rx;
    g_shim.analog[port][3] = ry;
}

SHIM_EXPORT void __cdecl shim_set_mouse_port(unsigned port, int16_t dx, int16_t dy, uint8_t buttons_mask) {
    if (port >= MAX_INPUT_PORTS) return;
    g_shim.mouse_dx[port] = dx;
    g_shim.mouse_dy[port] = dy;
    g_shim.mouse_buttons[port] = buttons_mask;
}

SHIM_EXPORT void __cdecl shim_send_key(unsigned keycode, int down, uint32_t character, uint16_t mods) {
    if (keycode < RETROK_MAX)
        g_shim.keyboard[keycode] = (uint8_t)(down ? 1 : 0);
    if (g_shim.kb_cb)
        g_shim.kb_cb(down != 0, keycode, character, mods);
}

SHIM_EXPORT void __cdecl shim_clear_keys(void) {
    for (unsigned k = 0; k < RETROK_MAX; k++) {
        if (g_shim.keyboard[k]) {
            g_shim.keyboard[k] = 0;
            if (g_shim.kb_cb)
                g_shim.kb_cb(false, k, 0, 0);
        }
    }
}

SHIM_EXPORT void* __cdecl shim_get_env_cb(void)          { return (void*)shim_environment_cb; }
SHIM_EXPORT void* __cdecl shim_get_video_cb(void)        { return (void*)shim_video_refresh_cb; }
SHIM_EXPORT void* __cdecl shim_get_audio_sample_cb(void) { return (void*)shim_audio_sample_cb; }
SHIM_EXPORT void* __cdecl shim_get_audio_batch_cb(void)  { return (void*)shim_audio_batch_cb; }
SHIM_EXPORT void* __cdecl shim_get_input_poll_cb(void)   { return (void*)shim_input_poll_cb; }
SHIM_EXPORT void* __cdecl shim_get_input_state_cb(void)  { return (void*)shim_input_state_cb; }

SHIM_EXPORT int __cdecl shim_consume_video(uint8_t* dst_bgra, int max_bytes, int* out_w, int* out_h) {
    if (!g_shim.video_dirty || g_shim.video_w <= 0 || g_shim.video_h <= 0 || !g_shim.video_bgra)
        return 0;

    int req = g_shim.video_w * g_shim.video_h * 4;
    if (out_w) *out_w = g_shim.video_w;
    if (out_h) *out_h = g_shim.video_h;
    if (!dst_bgra || max_bytes < req)
        return -req;

    memcpy(dst_bgra, g_shim.video_bgra, (size_t)req);
    g_shim.video_dirty = 0;
    return 1;
}

SHIM_EXPORT int __cdecl shim_drain_audio(uint8_t* dst_bytes, int max_bytes) {
    if (g_shim.audio_bytes <= 0) return 0;
    int copy = g_shim.audio_bytes <= max_bytes ? g_shim.audio_bytes : (max_bytes & ~3);
    if (copy > 0 && dst_bytes)
        memcpy(dst_bytes, g_shim.audio_buf, (size_t)copy);
    g_shim.audio_bytes = 0;
    return copy;
}

SHIM_EXPORT int __cdecl shim_get_rotation(void) {
    return g_shim.rotation;
}

SHIM_EXPORT int __cdecl shim_consume_av_update(float* out_aspect, double* out_fps, double* out_sr) {
    int mask = g_shim.av_dirty_mask;
    if (!mask) return 0;
    if (out_aspect) *out_aspect = g_shim.pending_aspect;
    if (out_fps) *out_fps = g_shim.pending_fps;
    if (out_sr) *out_sr = g_shim.pending_sr;
    g_shim.av_dirty_mask = 0;
    return mask;
}

SHIM_EXPORT int __cdecl shim_consume_message(char* dst_utf8, int max_bytes) {
    if (!g_shim.message_dirty) return 0;
    safe_copy(dst_utf8, max_bytes, g_shim.message_buf);
    g_shim.message_dirty = 0;
    return 1;
}

SHIM_EXPORT int __cdecl shim_supports_no_game(void) {
    return g_shim.supports_no_game;
}

SHIM_EXPORT int __cdecl shim_disk_has_control(void) {
    return g_shim.has_disk_control && g_shim.disk_cb.get_num_images && g_shim.disk_cb.set_eject_state;
}

SHIM_EXPORT int __cdecl shim_disk_get_eject_state(void) {
    if (!g_shim.has_disk_control || !g_shim.disk_cb.get_eject_state) return 0;
    return g_shim.disk_cb.get_eject_state() ? 1 : 0;
}

SHIM_EXPORT int __cdecl shim_disk_set_eject_state(int ejected) {
    if (!g_shim.has_disk_control || !g_shim.disk_cb.set_eject_state) return 0;
    return g_shim.disk_cb.set_eject_state(ejected != 0) ? 1 : 0;
}

SHIM_EXPORT unsigned __cdecl shim_disk_get_num_images(void) {
    if (!g_shim.has_disk_control || !g_shim.disk_cb.get_num_images) return 0;
    return g_shim.disk_cb.get_num_images();
}

SHIM_EXPORT unsigned __cdecl shim_disk_get_image_index(void) {
    if (!g_shim.has_disk_control || !g_shim.disk_cb.get_image_index) return 0;
    return g_shim.disk_cb.get_image_index();
}

SHIM_EXPORT int __cdecl shim_disk_set_image_index(unsigned index) {
    if (!g_shim.has_disk_control || !g_shim.disk_cb.set_image_index) return 0;
    return g_shim.disk_cb.set_image_index(index) ? 1 : 0;
}

SHIM_EXPORT int __cdecl shim_disk_add_image_index(void) {
    if (!g_shim.has_disk_control || !g_shim.disk_cb.add_image_index) return 0;
    return g_shim.disk_cb.add_image_index() ? 1 : 0;
}

SHIM_EXPORT int __cdecl shim_disk_replace_image_index(unsigned index, const char* path_utf8) {
    if (!g_shim.has_disk_control || !g_shim.disk_cb.replace_image_index) return 0;
    if (!path_utf8 || !path_utf8[0])
        return g_shim.disk_cb.replace_image_index(index, NULL) ? 1 : 0;
    retro_game_info_t info;
    memset(&info, 0, sizeof(info));
    info.path = path_utf8;
    return g_shim.disk_cb.replace_image_index(index, &info) ? 1 : 0;
}

SHIM_EXPORT int __cdecl shim_disk_get_image_label(unsigned index, char* dst_utf8, int max_bytes) {
    if (!dst_utf8 || max_bytes <= 0) return 0;
    dst_utf8[0] = '\0';
    if (!g_shim.has_disk_control || !g_shim.has_disk_ext) return 0;
    if (g_shim.disk_cb.get_image_label && g_shim.disk_cb.get_image_label(index, dst_utf8, (size_t)max_bytes) && dst_utf8[0])
        return 1;
    if (g_shim.disk_cb.get_image_path && g_shim.disk_cb.get_image_path(index, dst_utf8, (size_t)max_bytes) && dst_utf8[0])
        return 1;
    return 0;
}

SHIM_EXPORT uint32_t __cdecl shim_get_led_seen_mask(void) {
    return g_shim.led_seen_mask;
}

SHIM_EXPORT int __cdecl shim_get_led_state(int led) {
    if (led < 0 || led >= 16) return 0;
    return g_shim.led_states[led];
}
