/*
 * WPO First-Party WPE WebKit 2.48 Headless Bridge for LUMOS
 *
 * Architecture:
 *   - No X11, Xvfb, Wayland compositor daemon, or CDP WebSocket JSON layers.
 *   - Hardware-agnostic rendering backend selection (unified with LUMOS_RENDER_BACKEND):
 *       * Hardware GPU (/dev/dri/renderD128..135 + GBM/EGL/OpenGL ES 2.0+) ->
 *         wpe_fdo_initialize_for_egl_display()
 *       * Software-only / GPU-less devices or emulators (or LUMOS_RENDER_BACKEND=software) ->
 *         direct zero-copy wpe_fdo_initialize_shm() (native BGRA8888, zero swizzle)
 *   - Lock-free seqlock framebuffer at /dev/shm/lumos-wpe.fb (frame_seq odd=writing, even=ready)
 *   - Newline-delimited protocol over Unix domain socket /tmp/lumos-wpe.sock
 *   - Multi-tab support inside a single process
 */
#define _GNU_SOURCE
#include <errno.h>
#include <fcntl.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <sys/socket.h>
#include <sys/stat.h>
#include <sys/time.h>
#include <sys/un.h>
#include <unistd.h>

#include <glib.h>
#include <gio/gio.h>
#include <wayland-server-core.h>
#include <wpe/wpe.h>
#include <wpe/fdo.h>
#include <wpe/fdo-egl.h>
#if __has_include(<wpe/fdo-shm.h>)
#include <wpe/fdo-shm.h>
#elif __has_include(<wpe/unstable/fdo-shm.h>)
#include <wpe/unstable/fdo-shm.h>
#else
extern bool wpe_fdo_initialize_shm(void);
#endif
#include <wpe/webkit.h>

#include <gbm.h>
#include <EGL/egl.h>
#include <EGL/eglext.h>
#include <GLES2/gl2.h>
#include <GLES2/gl2ext.h>
#if defined(__ARM_NEON) || defined(__ARM_NEON__)
#include <arm_neon.h>
#endif

#ifndef GL_PIXEL_PACK_BUFFER
#define GL_PIXEL_PACK_BUFFER 0x88EB
#endif
#ifndef GL_STREAM_READ
#define GL_STREAM_READ 0x88E1
#endif
#ifndef GL_MAP_READ_BIT
#define GL_MAP_READ_BIT 0x0001
#endif

typedef void *(GL_APIENTRY *PFN_GL_MAP_BUFFER_RANGE)(GLenum target, GLintptr offset, GLsizeiptr length, GLbitfield access);
typedef GLboolean (GL_APIENTRY *PFN_GL_UNMAP_BUFFER)(GLenum target);

#define WPO_WPE_MAGIC      0x57504531U /* 'WPE1' */
#define WPO_WPE_MAX_DIM    1920U
#define WPO_WPE_HDR_BYTES  64U
#define WPO_WPE_FB_BYTES   (WPO_WPE_HDR_BYTES + (WPO_WPE_MAX_DIM * WPO_WPE_MAX_DIM * 4U))
#define WPO_WPE_MAX_TABS   16

#define WPO_FLAG_GPU_EGL   1U
#define WPO_FLAG_SHM       2U

typedef struct {
    uint32_t magic;
    uint32_t width;
    uint32_t height;
    uint32_t stride;
    uint32_t frame_seq; /* Seqlock: odd = writer active, even = complete frame ready */
    uint32_t flags;
    uint32_t reserved[10];
} WpoWpeFbHeader;

typedef struct WpoTab {
    int id;
    WebKitWebView *view;
    struct wpe_view_backend_exportable_fdo *exportable;
    struct wpe_view_backend *backend;
    WebKitFindController *finder;
    char url[2048];
    char title[512];
    int progress;
    bool is_loading;
    bool can_back;
    bool can_fwd;
    int find_matches;
} WpoTab;

static const char *UA_MOBILE =
    "Mozilla/5.0 (Linux; Android 14; Mobile) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1";
static const char *UA_DESKTOP =
    "Mozilla/5.0 (X11; Linux armv7l) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15";

static const char *DARK_CSS =
    "html { filter: invert(0.92) hue-rotate(180deg) !important; background: #101218 !important; }"
    "img, video, picture, canvas, svg, [style*='background-image'] { filter: invert(1) hue-rotate(180deg) !important; }";

/* Global bridge state */
static GMainLoop *g_loop = NULL;
static WebKitNetworkSession *g_net_session = NULL;
static WebKitSettings *g_settings = NULL;
static WebKitUserContentManager *g_ucm = NULL;
static WebKitScriptDialog *g_pending_dialog = NULL;

static WpoTab *g_tabs[WPO_WPE_MAX_TABS];
static int g_tab_count = 0;
static int g_active_tab_idx = -1;
static int g_next_tab_id = 1;

static uint32_t g_view_w = 400;
static uint32_t g_view_h = 640;
static float g_scale = 2.0f;
static double g_zoom = 1.0;
static bool g_dark_mode = false;
static bool g_desktop_mode = false;

/* Shared-memory framebuffer */
static int g_fb_fd = -1;
static uint8_t *g_fb_map = NULL;
static WpoWpeFbHeader *g_fb_hdr = NULL;
static uint8_t *g_fb_pixels = NULL;

/* Optional Hardware EGL/GBM GPU acceleration (any OpenGL ES 2.0+ DRM render node) */
static bool g_use_egl = false;
static bool g_has_read_bgra = false;
static char g_renderer_name[128] = "SHM-Skia";
static int g_drm_fd = -1;
static struct gbm_device *g_gbm_dev = NULL;
static EGLDisplay g_egl_dpy = EGL_NO_DISPLAY;
static EGLContext g_egl_ctx = EGL_NO_CONTEXT;
static EGLSurface g_egl_surf = EGL_NO_SURFACE;
static GLuint g_gl_fbo = 0;
static GLuint g_gl_tex = 0;
static PFNGLEGLIMAGETARGETTEXTURE2DOESPROC g_glEGLImageTargetTexture2DOES = NULL;
static bool g_egl_ctx_bound = false;
static bool g_fbo_verified = false;
static bool g_use_pbo = false;
static GLuint g_pbo[2] = { 0, 0 };
static int g_pbo_idx = 0;
static bool g_pbo_primed = false;
static uint32_t g_pbo_w = 0;
static uint32_t g_pbo_h = 0;
static guint g_pbo_flush_timer = 0;
static PFN_GL_MAP_BUFFER_RANGE g_glMapBufferRange = NULL;
static PFN_GL_UNMAP_BUFFER g_glUnmapBuffer = NULL;

/* Coalesced smooth scroll state */
static guint g_scroll_timer = 0;
static double g_pending_scroll_dx = 0.0;
static double g_pending_scroll_dy = 0.0;
static int g_pending_scroll_x = 0;
static int g_pending_scroll_y = 0;

/* Unix domain socket server */
static int g_srv_fd = -1;
static int g_cli_fd = -1;
static GIOChannel *g_cli_chan = NULL;
static guint g_cli_watch = 0;
static GString *g_cli_rx = NULL;

static uint32_t now_ms(void) {
    struct timeval tv;
    gettimeofday(&tv, NULL);
    return (uint32_t)((tv.tv_sec * 1000ULL) + (tv.tv_usec / 1000ULL));
}

static void send_line(const char *line) {
    if (g_cli_fd < 0 || !line) return;
    size_t len = strlen(line);
    (void)send(g_cli_fd, line, len, MSG_NOSIGNAL);
    if (len == 0 || line[len - 1] != '\n') {
        (void)send(g_cli_fd, "\n", 1, MSG_NOSIGNAL);
    }
}

static void sanitize_field(const char *src, char *dst, size_t cap) {
    size_t j = 0;
    if (!src) {
        if (cap > 0) dst[0] = '\0';
        return;
    }
    for (size_t i = 0; src[i] && j + 1 < cap; i++) {
        unsigned char c = (unsigned char)src[i];
        if (c == '\r' || c == '\n' || c == '\t') dst[j++] = ' ';
        else dst[j++] = (char)c;
    }
    dst[j] = '\0';
}

static void sanitize_tab_field(const char *src, char *dst, size_t cap) {
    size_t j = 0;
    if (!src) {
        if (cap > 0) dst[0] = '\0';
        return;
    }
    for (size_t i = 0; src[i] && j + 1 < cap; i++) {
        unsigned char c = (unsigned char)src[i];
        if (c == '\r' || c == '\n' || c == '\t' || c == '|') dst[j++] = ' ';
        else dst[j++] = (char)c;
    }
    dst[j] = '\0';
}

static WpoTab *active_tab(void) {
    if (g_active_tab_idx >= 0 && g_active_tab_idx < g_tab_count)
        return g_tabs[g_active_tab_idx];
    return NULL;
}

static void emit_state(void) {
    WpoTab *t = active_tab();
    char line[4096];
    char clean_title[512];
    char clean_url[2048];
    if (!t) {
        snprintf(line, sizeof(line), "STATE\t0\t0\t0\t0\t0\t%s\t\t", g_renderer_name);
        send_line(line);
        return;
    }
    sanitize_field(t->title, clean_title, sizeof(clean_title));
    sanitize_field(t->url, clean_url, sizeof(clean_url));
    snprintf(line, sizeof(line),
             "STATE\t%d\t%d\t%d\t%d\t%d\t%s\t%s\t%s",
             t->id,
             t->is_loading ? 1 : 0,
             t->progress,
             t->can_back ? 1 : 0,
             t->can_fwd ? 1 : 0,
             g_renderer_name,
             clean_url,
             clean_title);
    send_line(line);
}

static void emit_tabs(void) {
    GString *sb = g_string_new("TABS");
    for (int i = 0; i < g_tab_count; i++) {
        char ct[256], cu[512];
        sanitize_tab_field(g_tabs[i]->title, ct, sizeof(ct));
        sanitize_tab_field(g_tabs[i]->url, cu, sizeof(cu));
        g_string_append_printf(sb, "\t%d|%d|%s|%s",
                               g_tabs[i]->id,
                               (i == g_active_tab_idx) ? 1 : 0,
                               cu, ct);
    }
    send_line(sb->str);
    g_string_free(sb, TRUE);
}

static bool init_shm_fb(const char *path) {
    g_fb_fd = open(path, O_CREAT | O_RDWR, 0666);
    if (g_fb_fd < 0) {
        fprintf(stderr, "[wpo-wpe] open(%s) failed: %s\n", path, strerror(errno));
        return false;
    }
    if (ftruncate(g_fb_fd, (off_t)WPO_WPE_FB_BYTES) != 0) {
        fprintf(stderr, "[wpo-wpe] ftruncate failed: %s\n", strerror(errno));
        return false;
    }
    g_fb_map = mmap(NULL, WPO_WPE_FB_BYTES, PROT_READ | PROT_WRITE, MAP_SHARED, g_fb_fd, 0);
    if (g_fb_map == MAP_FAILED) {
        fprintf(stderr, "[wpo-wpe] mmap failed: %s\n", strerror(errno));
        g_fb_map = NULL;
        return false;
    }
    g_fb_hdr = (WpoWpeFbHeader *)g_fb_map;
    g_fb_pixels = g_fb_map + WPO_WPE_HDR_BYTES;
    memset(g_fb_hdr, 0, sizeof(*g_fb_hdr));
    g_fb_hdr->magic = WPO_WPE_MAGIC;
    g_fb_hdr->width = (uint32_t)(g_view_w * g_scale);
    g_fb_hdr->height = (uint32_t)(g_view_h * g_scale);
    g_fb_hdr->stride = g_fb_hdr->width * 4U;
    g_fb_hdr->frame_seq = 0U;
    return true;
}

static bool try_init_hardware_egl(void) {
    const char *force_shm = getenv("WPO_WPE_FORCE_SHM");
    const char *render_mode = getenv("LUMOS_RENDER_BACKEND");
    if ((force_shm && strcmp(force_shm, "1") == 0) ||
        (render_mode && (strcasecmp(render_mode, "software") == 0 || strcasecmp(render_mode, "cpu") == 0 || strcasecmp(render_mode, "sw") == 0))) {
        fprintf(stderr, "[wpo-wpe] Software backend requested -> using SHM backend\n");
        return false;
    }

    const char *render_node = getenv("LUMOS_DRM_NODE");
    if (!render_node || !render_node[0]) render_node = getenv("WPO_DRM_NODE");
    char scanned_node[64];
    if (render_node && render_node[0]) {
        g_drm_fd = open(render_node, O_RDWR | O_CLOEXEC);
    } else {
        for (int idx = 128; idx <= 135; idx++) {
            snprintf(scanned_node, sizeof(scanned_node), "/dev/dri/renderD%d", idx);
            g_drm_fd = open(scanned_node, O_RDWR | O_CLOEXEC);
            if (g_drm_fd >= 0) {
                render_node = scanned_node;
                break;
            }
        }
    }
    if (g_drm_fd < 0) {
        fprintf(stderr, "[wpo-wpe] No DRM render node available -> using SHM backend\n");
        return false;
    }

    g_gbm_dev = gbm_create_device(g_drm_fd);
    if (!g_gbm_dev) {
        fprintf(stderr, "[wpo-wpe] gbm_create_device failed -> using SHM backend\n");
        close(g_drm_fd); g_drm_fd = -1;
        return false;
    }

    PFNEGLGETPLATFORMDISPLAYEXTPROC get_plat_dpy =
        (PFNEGLGETPLATFORMDISPLAYEXTPROC)eglGetProcAddress("eglGetPlatformDisplayEXT");
    if (get_plat_dpy) {
        g_egl_dpy = get_plat_dpy(EGL_PLATFORM_GBM_KHR, g_gbm_dev, NULL);
    } else {
        g_egl_dpy = eglGetDisplay((EGLNativeDisplayType)g_gbm_dev);
    }

    EGLint maj = 0, min = 0;
    if (g_egl_dpy == EGL_NO_DISPLAY || !eglInitialize(g_egl_dpy, &maj, &min)) {
        fprintf(stderr, "[wpo-wpe] eglInitialize failed -> using SHM backend\n");
        goto fail_egl;
    }

    eglBindAPI(EGL_OPENGL_ES_API);
    static const EGLint cfg_attrs[] = {
        EGL_RENDERABLE_TYPE, EGL_OPENGL_ES2_BIT,
        EGL_RED_SIZE, 8, EGL_GREEN_SIZE, 8, EGL_BLUE_SIZE, 8, EGL_ALPHA_SIZE, 8,
        EGL_NONE
    };
    EGLConfig cfg = NULL;
    EGLint ncfg = 0;
    if (!eglChooseConfig(g_egl_dpy, cfg_attrs, &cfg, 1, &ncfg) || ncfg < 1) {
        static const EGLint fallback_attrs[] = { EGL_RENDERABLE_TYPE, EGL_OPENGL_ES2_BIT, EGL_NONE };
        if (!eglChooseConfig(g_egl_dpy, fallback_attrs, &cfg, 1, &ncfg) || ncfg < 1) {
            fprintf(stderr, "[wpo-wpe] eglChooseConfig failed (err=0x%x) -> using SHM backend\n", eglGetError());
            goto fail_egl;
        }
    }

    static const EGLint ctx_attrs[] = { EGL_CONTEXT_CLIENT_VERSION, 2, EGL_NONE };
    g_egl_ctx = eglCreateContext(g_egl_dpy, cfg, EGL_NO_CONTEXT, ctx_attrs);
    if (g_egl_ctx == EGL_NO_CONTEXT) {
        fprintf(stderr, "[wpo-wpe] eglCreateContext failed -> using SHM backend\n");
        goto fail_egl;
    }
    if (!eglMakeCurrent(g_egl_dpy, EGL_NO_SURFACE, EGL_NO_SURFACE, g_egl_ctx)) {
        static const EGLint pbuf_attrs[] = { EGL_WIDTH, 1, EGL_HEIGHT, 1, EGL_NONE };
        g_egl_surf = eglCreatePbufferSurface(g_egl_dpy, cfg, pbuf_attrs);
        if (g_egl_surf == EGL_NO_SURFACE || !eglMakeCurrent(g_egl_dpy, g_egl_surf, g_egl_surf, g_egl_ctx)) {
            fprintf(stderr, "[wpo-wpe] eglMakeCurrent failed -> using SHM backend\n");
            goto fail_egl;
        }
    }

    const char *gl_ren = (const char *)glGetString(GL_RENDERER);
    if (!gl_ren) gl_ren = "unknown";
    const char *gl_ver = (const char *)glGetString(GL_VERSION);
    const char *gl_exts = (const char *)glGetString(GL_EXTENSIONS);
    g_has_read_bgra = (gl_exts && strstr(gl_exts, "GL_EXT_read_format_bgra") != NULL);
    g_glMapBufferRange = (PFN_GL_MAP_BUFFER_RANGE)eglGetProcAddress("glMapBufferRange");
    g_glUnmapBuffer = (PFN_GL_UNMAP_BUFFER)eglGetProcAddress("glUnmapBuffer");
    bool is_gles3 = (gl_ver && strstr(gl_ver, "ES 3.") != NULL);
    fprintf(stderr, "[wpo-wpe] EGL %d.%d GL='%s' GL_RENDERER='%s' node=%s bgra=%d gles3=%d\n",
            maj, min, gl_ver ? gl_ver : "?", gl_ren, render_node, g_has_read_bgra ? 1 : 0, is_gles3 ? 1 : 0);

    /* Never burn CPU cycles doing software llvmpipe->glReadPixels; direct SHM is faster on CPU-only devices. */
    bool force_gpu = (render_mode && strcasecmp(render_mode, "gpu") == 0);
    if (!force_gpu && (strcasestr(gl_ren, "llvmpipe") || strcasestr(gl_ren, "softpipe") || strcasestr(gl_ren, "swrast"))) {
        fprintf(stderr, "[wpo-wpe] Software GL renderer detected -> preferring direct SHM backend\n");
        goto fail_egl;
    }

    g_glEGLImageTargetTexture2DOES =
        (PFNGLEGLIMAGETARGETTEXTURE2DOESPROC)eglGetProcAddress("glEGLImageTargetTexture2DOES");
    if (!g_glEGLImageTargetTexture2DOES) {
        fprintf(stderr, "[wpo-wpe] Missing glEGLImageTargetTexture2DOES -> using SHM backend\n");
        goto fail_egl;
    }

    if (!wpe_fdo_initialize_for_egl_display(g_egl_dpy)) {
        fprintf(stderr, "[wpo-wpe] wpe_fdo_initialize_for_egl_display failed -> using SHM backend\n");
        goto fail_egl;
    }

    glGenFramebuffers(1, &g_gl_fbo);
    glGenTextures(1, &g_gl_tex);
    glBindTexture(GL_TEXTURE_2D, g_gl_tex);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
    glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
    glPixelStorei(GL_PACK_ALIGNMENT, 4);
    if (is_gles3 && g_glMapBufferRange && g_glUnmapBuffer) {
        glGenBuffers(2, g_pbo);
        if (g_pbo[0] && g_pbo[1] && glGetError() == GL_NO_ERROR) {
            g_use_pbo = true;
        }
    }
    g_egl_ctx_bound = true;
    snprintf(g_renderer_name, sizeof(g_renderer_name), "GPU:%s", gl_ren);
    g_use_egl = true;
    return true;

fail_egl:
    if (g_egl_dpy != EGL_NO_DISPLAY) {
        eglMakeCurrent(g_egl_dpy, EGL_NO_SURFACE, EGL_NO_SURFACE, EGL_NO_CONTEXT);
        if (g_egl_surf != EGL_NO_SURFACE) eglDestroySurface(g_egl_dpy, g_egl_surf);
        if (g_egl_ctx != EGL_NO_CONTEXT) eglDestroyContext(g_egl_dpy, g_egl_ctx);
        eglTerminate(g_egl_dpy);
    }
    g_egl_surf = EGL_NO_SURFACE;
    g_egl_ctx = EGL_NO_CONTEXT;
    g_egl_dpy = EGL_NO_DISPLAY;
    if (g_gbm_dev) { gbm_device_destroy(g_gbm_dev); g_gbm_dev = NULL; }
    if (g_drm_fd >= 0) { close(g_drm_fd); g_drm_fd = -1; }
    return false;
}

static inline void seqlock_begin(void) {
    uint32_t s = g_fb_hdr->frame_seq;
    if ((s & 1U) == 0U) s += 1U;
    __atomic_store_n(&g_fb_hdr->frame_seq, s, __ATOMIC_RELEASE);
    __sync_synchronize();
}

static inline void seqlock_end(void) {
    __sync_synchronize();
    uint32_t s = g_fb_hdr->frame_seq;
    if ((s & 1U) != 0U) s += 1U;
    else s += 2U;
    __atomic_store_n(&g_fb_hdr->frame_seq, s, __ATOMIC_RELEASE);
}

static void on_export_shm_buffer(void *data, struct wpe_fdo_shm_exported_buffer *exported) {
    WpoTab *tab = (WpoTab *)data;
    WpoTab *act = active_tab();
    struct wl_shm_buffer *shm = wpe_fdo_shm_exported_buffer_get_shm_buffer(exported);
    if (tab && tab == act && shm && g_fb_hdr && g_fb_pixels) {
        wl_shm_buffer_begin_access(shm);
        int32_t w = wl_shm_buffer_get_width(shm);
        int32_t h = wl_shm_buffer_get_height(shm);
        int32_t stride = wl_shm_buffer_get_stride(shm);
        const uint8_t *src = (const uint8_t *)wl_shm_buffer_get_data(shm);
        if (src && w > 0 && h > 0) {
            uint32_t cw = (uint32_t)w > WPO_WPE_MAX_DIM ? WPO_WPE_MAX_DIM : (uint32_t)w;
            uint32_t ch = (uint32_t)h > WPO_WPE_MAX_DIM ? WPO_WPE_MAX_DIM : (uint32_t)h;
            uint32_t dst_stride = cw * 4U;
            seqlock_begin();
            if ((uint32_t)stride == dst_stride) {
                memcpy(g_fb_pixels, src, (size_t)dst_stride * (size_t)ch);
            } else {
                for (uint32_t y = 0; y < ch; y++) {
                    memcpy(g_fb_pixels + ((size_t)y * dst_stride), src + ((size_t)y * (size_t)stride), dst_stride);
                }
            }
            g_fb_hdr->width = cw;
            g_fb_hdr->height = ch;
            g_fb_hdr->stride = dst_stride;
            g_fb_hdr->flags = WPO_FLAG_SHM;
            seqlock_end();
        }
        wl_shm_buffer_end_access(shm);
    }
    if (tab && tab->exportable) {
        wpe_view_backend_exportable_fdo_dispatch_release_shm_exported_buffer(tab->exportable, exported);
        wpe_view_backend_exportable_fdo_dispatch_frame_complete(tab->exportable);
    }
}

static inline void copy_rgba_to_bgra(const uint8_t *src, uint8_t *dst, size_t count) {
    size_t i = 0;
#if defined(__ARM_NEON) || defined(__ARM_NEON__)
    uint8x16_t alpha = vdupq_n_u8(0xFF);
    for (; i + 16 <= count; i += 16) {
        uint8x16x4_t px = vld4q_u8(src + (i * 4U));
        uint8x16_t tmp = px.val[0];
        px.val[0] = px.val[2];
        px.val[2] = tmp;
        px.val[3] = alpha;
        vst4q_u8(dst + (i * 4U), px);
    }
#endif
    const uint32_t *s32 = (const uint32_t *)src;
    uint32_t *d32 = (uint32_t *)dst;
    for (; i < count; i++) {
        uint32_t c = s32[i];
        d32[i] = 0xFF000000U | (c & 0x0000FF00U) | ((c & 0x00FF0000U) >> 16) | ((c & 0x000000FFU) << 16);
    }
}

static inline void publish_mapped_frame(const void *src, uint32_t cw, uint32_t ch) {
    if (!src || !g_fb_hdr || !g_fb_pixels) return;
    size_t count = (size_t)cw * (size_t)ch;
    seqlock_begin();
    if (g_has_read_bgra) {
        memcpy(g_fb_pixels, src, count * 4U);
    } else {
        copy_rgba_to_bgra((const uint8_t *)src, g_fb_pixels, count);
    }
    g_fb_hdr->width = cw;
    g_fb_hdr->height = ch;
    g_fb_hdr->stride = cw * 4U;
    g_fb_hdr->flags = WPO_FLAG_GPU_EGL;
    seqlock_end();
}

static gboolean on_pbo_flush_timer(gpointer data) {
    (void)data;
    g_pbo_flush_timer = 0;
    if (!g_use_egl || !g_use_pbo || !g_pbo_primed || g_pbo_w == 0 || g_pbo_h == 0) {
        return G_SOURCE_REMOVE;
    }
    if (!g_egl_ctx_bound || eglGetCurrentContext() != g_egl_ctx) {
        eglMakeCurrent(g_egl_dpy, g_egl_surf, g_egl_surf, g_egl_ctx);
        g_egl_ctx_bound = true;
    }
    int last_written = 1 - g_pbo_idx;
    size_t bytes = (size_t)g_pbo_w * (size_t)g_pbo_h * 4U;
    glBindBuffer(GL_PIXEL_PACK_BUFFER, g_pbo[last_written]);
    void *mapped = g_glMapBufferRange(GL_PIXEL_PACK_BUFFER, 0, (GLsizeiptr)bytes, GL_MAP_READ_BIT);
    if (mapped) {
        publish_mapped_frame(mapped, g_pbo_w, g_pbo_h);
        g_glUnmapBuffer(GL_PIXEL_PACK_BUFFER);
    }
    glBindBuffer(GL_PIXEL_PACK_BUFFER, 0);
    g_pbo_primed = false;
    return G_SOURCE_REMOVE;
}

static void on_export_egl_image(void *data, struct wpe_fdo_egl_exported_image *image) {
    WpoTab *tab = (WpoTab *)data;
    WpoTab *act = active_tab();
    if (tab && tab == act && image && g_fb_hdr && g_fb_pixels && g_use_egl) {
        EGLImageKHR egl_img = wpe_fdo_egl_exported_image_get_egl_image(image);
        uint32_t w = wpe_fdo_egl_exported_image_get_width(image);
        uint32_t h = wpe_fdo_egl_exported_image_get_height(image);
        if (egl_img != EGL_NO_IMAGE_KHR && w > 0 && h > 0) {
            uint32_t cw = w > WPO_WPE_MAX_DIM ? WPO_WPE_MAX_DIM : w;
            uint32_t ch = h > WPO_WPE_MAX_DIM ? WPO_WPE_MAX_DIM : h;
            if (!g_egl_ctx_bound || eglGetCurrentContext() != g_egl_ctx) {
                eglMakeCurrent(g_egl_dpy, g_egl_surf, g_egl_surf, g_egl_ctx);
                g_egl_ctx_bound = true;
            }
            glBindTexture(GL_TEXTURE_2D, g_gl_tex);
            g_glEGLImageTargetTexture2DOES(GL_TEXTURE_2D, (GLeglImageOES)egl_img);
            glBindFramebuffer(GL_FRAMEBUFFER, g_gl_fbo);
            glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, g_gl_tex, 0);
            if (!g_fbo_verified) {
                if (glCheckFramebufferStatus(GL_FRAMEBUFFER) == GL_FRAMEBUFFER_COMPLETE) {
                    g_fbo_verified = true;
                }
            }
            if (g_fbo_verified) {
                GLenum fmt = g_has_read_bgra ? GL_BGRA_EXT : GL_RGBA;
                if (g_use_pbo) {
                    size_t bytes = (size_t)cw * (size_t)ch * 4U;
                    if (g_pbo_w != cw || g_pbo_h != ch) {
                        for (int b = 0; b < 2; b++) {
                            glBindBuffer(GL_PIXEL_PACK_BUFFER, g_pbo[b]);
                            glBufferData(GL_PIXEL_PACK_BUFFER, (GLsizeiptr)bytes, NULL, GL_STREAM_READ);
                        }
                        glBindBuffer(GL_PIXEL_PACK_BUFFER, 0);
                        g_pbo_w = cw;
                        g_pbo_h = ch;
                        g_pbo_idx = 0;
                        g_pbo_primed = false;
                    }
                    if (g_pbo_flush_timer) {
                        g_source_remove(g_pbo_flush_timer);
                        g_pbo_flush_timer = 0;
                    }
                    int read_idx = g_pbo_idx;
                    glBindBuffer(GL_PIXEL_PACK_BUFFER, g_pbo[read_idx]);
                    glReadPixels(0, 0, (GLsizei)cw, (GLsizei)ch, fmt, GL_UNSIGNED_BYTE, 0);
                    if (g_pbo_primed) {
                        int prev_idx = 1 - read_idx;
                        glBindBuffer(GL_PIXEL_PACK_BUFFER, g_pbo[prev_idx]);
                        void *mapped = g_glMapBufferRange(GL_PIXEL_PACK_BUFFER, 0, (GLsizeiptr)bytes, GL_MAP_READ_BIT);
                        if (mapped) {
                            publish_mapped_frame(mapped, cw, ch);
                            g_glUnmapBuffer(GL_PIXEL_PACK_BUFFER);
                        }
                    }
                    glBindBuffer(GL_PIXEL_PACK_BUFFER, 0);
                    g_pbo_idx = 1 - read_idx;
                    g_pbo_primed = true;
                    g_pbo_flush_timer = g_timeout_add(45, on_pbo_flush_timer, NULL);
                } else {
                    seqlock_begin();
                    if (g_has_read_bgra) {
                        glReadPixels(0, 0, (GLsizei)cw, (GLsizei)ch, GL_BGRA_EXT, GL_UNSIGNED_BYTE, g_fb_pixels);
                    } else {
                        glReadPixels(0, 0, (GLsizei)cw, (GLsizei)ch, GL_RGBA, GL_UNSIGNED_BYTE, g_fb_pixels);
                        copy_rgba_to_bgra(g_fb_pixels, g_fb_pixels, (size_t)cw * (size_t)ch);
                    }
                    g_fb_hdr->width = cw;
                    g_fb_hdr->height = ch;
                    g_fb_hdr->stride = cw * 4U;
                    g_fb_hdr->flags = WPO_FLAG_GPU_EGL;
                    seqlock_end();
                }
            }
            glBindFramebuffer(GL_FRAMEBUFFER, 0);
        }
    }
    if (tab && tab->exportable) {
        wpe_view_backend_exportable_fdo_egl_dispatch_release_exported_image(tab->exportable, image);
        wpe_view_backend_exportable_fdo_dispatch_frame_complete(tab->exportable);
    }
}

static struct wpe_view_backend_exportable_fdo_client g_shm_client = {
    .export_buffer_resource = NULL,
    .export_dmabuf_resource = NULL,
    .export_shm_buffer = on_export_shm_buffer,
};

static struct wpe_view_backend_exportable_fdo_egl_client g_egl_client = {
    .export_egl_image = NULL,
    .export_fdo_egl_image = on_export_egl_image,
    .export_shm_buffer = on_export_shm_buffer,
};

static void sync_tab_props(WpoTab *tab) {
    if (!tab || !tab->view) return;
    const char *u = webkit_web_view_get_uri(tab->view);
    const char *t = webkit_web_view_get_title(tab->view);
    if (u) snprintf(tab->url, sizeof(tab->url), "%s", u);
    if (t) snprintf(tab->title, sizeof(tab->title), "%s", t);
    tab->is_loading = webkit_web_view_is_loading(tab->view);
    tab->progress = (int)(webkit_web_view_get_estimated_load_progress(tab->view) * 100.0 + 0.5);
    tab->can_back = webkit_web_view_can_go_back(tab->view);
    tab->can_fwd = webkit_web_view_can_go_forward(tab->view);
}

static void on_load_changed(WebKitWebView *view, WebKitLoadEvent ev, gpointer data) {
    (void)view; (void)ev;
    WpoTab *tab = (WpoTab *)data;
    sync_tab_props(tab);
    if (tab == active_tab()) emit_state();
    emit_tabs();
}

static void on_notify_prop(GObject *obj, GParamSpec *pspec, gpointer data) {
    (void)obj; (void)pspec;
    WpoTab *tab = (WpoTab *)data;
    sync_tab_props(tab);
    if (tab == active_tab()) emit_state();
}

static void on_find_counted(WebKitFindController *fc, guint count, gpointer data) {
    (void)fc;
    WpoTab *tab = (WpoTab *)data;
    tab->find_matches = (int)count;
    char msg[64];
    snprintf(msg, sizeof(msg), "FIND\t%d", (int)count);
    send_line(msg);
}

static gboolean on_script_dialog(WebKitWebView *view, WebKitScriptDialog *dialog, gpointer data) {
    (void)view; (void)data;
    if (g_pending_dialog) {
        webkit_script_dialog_close(g_pending_dialog);
        webkit_script_dialog_unref(g_pending_dialog);
        g_pending_dialog = NULL;
    }
    g_pending_dialog = webkit_script_dialog_ref(dialog);
    WebKitScriptDialogType dtype = webkit_script_dialog_get_dialog_type(dialog);
    const char *type_str = "alert";
    if (dtype == WEBKIT_SCRIPT_DIALOG_CONFIRM || dtype == WEBKIT_SCRIPT_DIALOG_BEFORE_UNLOAD_CONFIRM) type_str = "confirm";
    else if (dtype == WEBKIT_SCRIPT_DIALOG_PROMPT) type_str = "prompt";

    char clean_msg[1024], clean_def[512];
    sanitize_field(webkit_script_dialog_get_message(dialog), clean_msg, sizeof(clean_msg));
    const char *def = (dtype == WEBKIT_SCRIPT_DIALOG_PROMPT) ? webkit_script_dialog_prompt_get_default_text(dialog) : "";
    sanitize_field(def, clean_def, sizeof(clean_def));

    char line[1800];
    snprintf(line, sizeof(line), "DIALOG\t%s\t%s\t%s", type_str, clean_msg, clean_def);
    send_line(line);
    return TRUE;
}

static gboolean on_decide_policy(WebKitWebView *view, WebKitPolicyDecision *dec,
                                 WebKitPolicyDecisionType type, gpointer data) {
    (void)data;
    if (type == WEBKIT_POLICY_DECISION_TYPE_NEW_WINDOW_ACTION) {
        WebKitNavigationAction *act = webkit_navigation_policy_decision_get_navigation_action(
            WEBKIT_NAVIGATION_POLICY_DECISION(dec));
        WebKitURIRequest *req = webkit_navigation_action_get_request(act);
        const char *uri = req ? webkit_uri_request_get_uri(req) : NULL;
        if (uri && uri[0]) {
            webkit_web_view_load_uri(view, uri);
        }
        webkit_policy_decision_ignore(dec);
        return TRUE;
    }
    return FALSE;
}

static WpoTab *create_tab(const char *initial_url) {
    if (g_tab_count >= WPO_WPE_MAX_TABS) return active_tab();
    WpoTab *tab = (WpoTab *)calloc(1, sizeof(WpoTab));
    if (!tab) return NULL;
    tab->id = g_next_tab_id++;

    if (g_use_egl) {
        tab->exportable = wpe_view_backend_exportable_fdo_egl_create(&g_egl_client, tab, g_view_w, g_view_h);
    } else {
        tab->exportable = wpe_view_backend_exportable_fdo_create(&g_shm_client, tab, g_view_w, g_view_h);
    }
    if (!tab->exportable) {
        fprintf(stderr, "[wpo-wpe] Failed to create exportable backend\n");
        free(tab);
        return NULL;
    }

    tab->backend = wpe_view_backend_exportable_fdo_get_view_backend(tab->exportable);

    WebKitWebViewBackend *wk_be = webkit_web_view_backend_new(
        tab->backend, (GDestroyNotify)wpe_view_backend_exportable_fdo_destroy, tab->exportable);

    tab->view = WEBKIT_WEB_VIEW(g_object_new(
        WEBKIT_TYPE_WEB_VIEW,
        "backend", wk_be,
        "network-session", g_net_session,
        "settings", g_settings,
        "user-content-manager", g_ucm,
        NULL));

    /* Dispatch scale & size AFTER WebKitWebView attaches its WPE backend client so HiDPI applies on Frame 1! */
    wpe_view_backend_dispatch_set_device_scale_factor(tab->backend, g_scale);
    wpe_view_backend_dispatch_set_size(tab->backend, g_view_w, g_view_h);

    webkit_web_view_set_zoom_level(tab->view, g_zoom);
    tab->finder = webkit_web_view_get_find_controller(tab->view);

    g_signal_connect(tab->view, "load-changed", G_CALLBACK(on_load_changed), tab);
    g_signal_connect(tab->view, "notify::title", G_CALLBACK(on_notify_prop), tab);
    g_signal_connect(tab->view, "notify::uri", G_CALLBACK(on_notify_prop), tab);
    g_signal_connect(tab->view, "notify::estimated-load-progress", G_CALLBACK(on_notify_prop), tab);
    g_signal_connect(tab->view, "notify::is-loading", G_CALLBACK(on_notify_prop), tab);
    g_signal_connect(tab->view, "decide-policy", G_CALLBACK(on_decide_policy), tab);
    g_signal_connect(tab->view, "script-dialog", G_CALLBACK(on_script_dialog), tab);
    g_signal_connect(tab->finder, "counted-matches", G_CALLBACK(on_find_counted), tab);

    if (g_active_tab_idx >= 0 && g_active_tab_idx < g_tab_count) {
        wpe_view_backend_remove_activity_state(g_tabs[g_active_tab_idx]->backend,
            wpe_view_activity_state_visible | wpe_view_activity_state_focused);
    }

    g_tabs[g_tab_count++] = tab;
    g_active_tab_idx = g_tab_count - 1;
    wpe_view_backend_add_activity_state(tab->backend,
        wpe_view_activity_state_visible | wpe_view_activity_state_focused | wpe_view_activity_state_in_window);

    if (initial_url && initial_url[0]) {
        snprintf(tab->url, sizeof(tab->url), "%s", initial_url);
        webkit_web_view_load_uri(tab->view, initial_url);
    }
    emit_state();
    emit_tabs();
    return tab;
}

static void switch_tab(int id) {
    for (int i = 0; i < g_tab_count; i++) {
        if (g_tabs[i]->id == id) {
            if (g_active_tab_idx >= 0 && g_active_tab_idx < g_tab_count && g_active_tab_idx != i) {
                wpe_view_backend_remove_activity_state(g_tabs[g_active_tab_idx]->backend,
                    wpe_view_activity_state_visible | wpe_view_activity_state_focused);
            }
            g_active_tab_idx = i;
            wpe_view_backend_add_activity_state(g_tabs[i]->backend,
                wpe_view_activity_state_visible | wpe_view_activity_state_focused | wpe_view_activity_state_in_window);
            wpe_view_backend_dispatch_set_device_scale_factor(g_tabs[i]->backend, g_scale);
            wpe_view_backend_dispatch_set_size(g_tabs[i]->backend, g_view_w, g_view_h);
            sync_tab_props(g_tabs[i]);
            emit_state();
            emit_tabs();
            return;
        }
    }
}

static void destroy_tab_at(int idx) {
    WpoTab *tab = g_tabs[idx];
    if (!tab) return;
    if (tab->finder) g_signal_handlers_disconnect_by_data(tab->finder, tab);
    if (tab->view) {
        g_signal_handlers_disconnect_by_data(tab->view, tab);
        g_object_unref(tab->view);
    }
    free(tab);
    for (int i = idx; i + 1 < g_tab_count; i++) g_tabs[i] = g_tabs[i + 1];
    g_tabs[--g_tab_count] = NULL;
}

static void close_tab(int id) {
    int idx = -1;
    for (int i = 0; i < g_tab_count; i++) {
        if (g_tabs[i]->id == id) { idx = i; break; }
    }
    if (idx < 0) return;
    if (g_tab_count == 1) {
        webkit_web_view_load_uri(g_tabs[0]->view, "https://www.google.nl");
        return;
    }
    destroy_tab_at(idx);
    if (g_active_tab_idx >= g_tab_count) g_active_tab_idx = g_tab_count - 1;
    switch_tab(g_tabs[g_active_tab_idx]->id);
}

static void close_all_tabs_except_new(const char *home_url) {
    while (g_tab_count > 1) {
        destroy_tab_at(g_tab_count - 1);
    }
    g_active_tab_idx = 0;
    if (g_tab_count == 1) {
        const char *u = (home_url && home_url[0]) ? home_url : "https://www.google.nl";
        webkit_web_view_load_uri(g_tabs[0]->view, u);
        switch_tab(g_tabs[0]->id);
    } else {
        create_tab((home_url && home_url[0]) ? home_url : "https://www.google.nl");
    }
}

static void on_js_str_reply(GObject *src, GAsyncResult *res, gpointer user_data) {
    const char *prefix = (const char *)user_data;
    GError *err = NULL;
    JSCValue *val = webkit_web_view_evaluate_javascript_finish(WEBKIT_WEB_VIEW(src), res, &err);
    if (err) { g_error_free(err); return; }
    if (val && jsc_value_is_string(val)) {
        char *s = jsc_value_to_string(val);
        if (s && s[0]) {
            GString *out = g_string_new(prefix);
            g_string_append_c(out, '\t');
            for (const char *p = s; *p; p++) {
                if (*p == '\r' || *p == '\n') g_string_append_c(out, ' ');
                else g_string_append_c(out, *p);
            }
            send_line(out->str);
            g_string_free(out, TRUE);
        }
        g_free(s);
    }
    if (val) g_object_unref(val);
}

static void on_js_editable_done(GObject *src, GAsyncResult *res, gpointer user_data) {
    (void)user_data;
    GError *err = NULL;
    JSCValue *val = webkit_web_view_evaluate_javascript_finish(WEBKIT_WEB_VIEW(src), res, &err);
    if (err) { g_error_free(err); return; }
    if (val && jsc_value_is_boolean(val)) {
        gboolean ed = jsc_value_to_boolean(val);
        send_line(ed ? "EDITABLE\t1" : "EDITABLE\t0");
    }
    if (val) g_object_unref(val);
}

static gboolean check_editable_cb(gpointer data) {
    int expected_id = GPOINTER_TO_INT(data);
    WpoTab *tab = active_tab();
    if (!tab || !tab->view || tab->id != expected_id) return G_SOURCE_REMOVE;
    const char *js =
        "(function(){var e=document.activeElement;"
        "while(e&&e.shadowRoot&&e.shadowRoot.activeElement)e=e.shadowRoot.activeElement;"
        "if(!e)return false;var t=(e.tagName||'').toUpperCase();"
        "var ed=!!e.isContentEditable||t==='TEXTAREA'||(t==='INPUT'&&!/^(button|submit|reset|checkbox|radio|hidden|file|image|range|color)$/i.test(e.type||'text'));"
        "if(ed&&e.scrollIntoView){try{e.scrollIntoView({block:'center',behavior:'instant'});}catch(_){}}"
        "return ed;})()";
    webkit_web_view_evaluate_javascript(tab->view, js, -1, NULL, NULL, NULL, on_js_editable_done, NULL);
    return G_SOURCE_REMOVE;
}

static void dispatch_pointer_tap(WpoTab *tab, int x, int y) {
    if (!tab || !tab->backend) return;
    uint32_t ts = now_ms();
    struct wpe_input_pointer_event mv = {
        .type = wpe_input_pointer_event_type_motion,
        .time = ts, .x = x, .y = y, .button = 0, .state = 0, .modifiers = 0
    };
    struct wpe_input_pointer_event dn = {
        .type = wpe_input_pointer_event_type_button,
        .time = ts + 1, .x = x, .y = y, .button = 1, .state = 1, .modifiers = 0
    };
    struct wpe_input_pointer_event up = {
        .type = wpe_input_pointer_event_type_button,
        .time = ts + 25, .x = x, .y = y, .button = 1, .state = 0, .modifiers = 0
    };
    wpe_view_backend_dispatch_pointer_event(tab->backend, &mv);
    wpe_view_backend_dispatch_pointer_event(tab->backend, &dn);
    wpe_view_backend_dispatch_pointer_event(tab->backend, &up);
    g_timeout_add(95, check_editable_cb, GINT_TO_POINTER(tab->id));
    g_timeout_add(260, check_editable_cb, GINT_TO_POINTER(tab->id));
}

static void dispatch_key_press(WpoTab *tab, uint32_t key_code, uint32_t hw_code) {
    if (!tab || !tab->backend) return;
    uint32_t ts = now_ms();
    struct wpe_input_keyboard_event dn = {
        .time = ts, .key_code = key_code, .hardware_key_code = hw_code, .pressed = true, .modifiers = 0
    };
    struct wpe_input_keyboard_event up = {
        .time = ts + 10, .key_code = key_code, .hardware_key_code = hw_code, .pressed = false, .modifiers = 0
    };
    wpe_view_backend_dispatch_keyboard_event(tab->backend, &dn);
    wpe_view_backend_dispatch_keyboard_event(tab->backend, &up);
}

static void dispatch_scroll_now(WpoTab *tab, int x, int y, double dx, double dy) {
    if (!tab || !tab->backend) return;
    struct wpe_input_axis_2d_event ev;
    memset(&ev, 0, sizeof(ev));
    ev.base.type = (enum wpe_input_axis_event_type)(
        wpe_input_axis_event_type_motion_smooth | wpe_input_axis_event_type_mask_2d);
    ev.base.time = now_ms();
    ev.base.x = x;
    ev.base.y = y;
    ev.x_axis = dx;
    ev.y_axis = dy;
    wpe_view_backend_dispatch_axis_event(tab->backend, &ev.base);
}

static gboolean on_flush_scroll_cb(gpointer data) {
    (void)data;
    g_scroll_timer = 0;
    WpoTab *tab = active_tab();
    if (tab && (g_pending_scroll_dx != 0.0 || g_pending_scroll_dy != 0.0)) {
        double dx = g_pending_scroll_dx;
        double dy = g_pending_scroll_dy;
        g_pending_scroll_dx = 0.0;
        g_pending_scroll_dy = 0.0;
        dispatch_scroll_now(tab, g_pending_scroll_x, g_pending_scroll_y, dx, dy);
    }
    return G_SOURCE_REMOVE;
}

static void handle_command(char *line) {
    size_t len = strlen(line);
    while (len > 0 && (line[len - 1] == '\r' || line[len - 1] == '\n')) line[--len] = '\0';
    if (len == 0) return;

    WpoTab *tab = active_tab();

    if (strncmp(line, "NAV ", 4) == 0) {
        if (tab) webkit_web_view_load_uri(tab->view, line + 4);
    } else if (strcmp(line, "BACK") == 0) {
        if (tab) webkit_web_view_go_back(tab->view);
    } else if (strcmp(line, "FWD") == 0) {
        if (tab) webkit_web_view_go_forward(tab->view);
    } else if (strcmp(line, "RELOAD") == 0) {
        if (tab) webkit_web_view_reload(tab->view);
    } else if (strcmp(line, "STOP") == 0) {
        if (tab) webkit_web_view_stop_loading(tab->view);
    } else if (strncmp(line, "RESIZE ", 7) == 0) {
        unsigned w = 400, h = 640;
        float sc = 2.0f;
        if (sscanf(line + 7, "%u %u %f", &w, &h, &sc) >= 2 && w >= 120 && h >= 120) {
            if (sc < 0.5f) sc = 0.5f;
            if (sc > 4.0f) sc = 4.0f;
            if ((uint32_t)(w * sc) > WPO_WPE_MAX_DIM) sc = (float)WPO_WPE_MAX_DIM / (float)w;
            if ((uint32_t)(h * sc) > WPO_WPE_MAX_DIM) sc = (float)WPO_WPE_MAX_DIM / (float)h;
            g_view_w = w; g_view_h = h; g_scale = sc;
            for (int i = 0; i < g_tab_count; i++) {
                if (g_tabs[i] && g_tabs[i]->backend) {
                    wpe_view_backend_dispatch_set_device_scale_factor(g_tabs[i]->backend, g_scale);
                    wpe_view_backend_dispatch_set_size(g_tabs[i]->backend, g_view_w, g_view_h);
                }
            }
        }
    } else if (strncmp(line, "TAP ", 4) == 0) {
        int x = 0, y = 0;
        if (sscanf(line + 4, "%d %d", &x, &y) == 2 && tab) {
            dispatch_pointer_tap(tab, x, y);
        }
    } else if (strncmp(line, "SCROLL ", 7) == 0) {
        int x = 0, y = 0;
        double dx = 0.0, dy = 0.0;
        if (sscanf(line + 7, "%d %d %lf %lf", &x, &y, &dx, &dy) == 4 && tab && tab->backend) {
            if (g_scroll_timer == 0) {
                dispatch_scroll_now(tab, x, y, dx, dy);
                g_scroll_timer = g_timeout_add(12, on_flush_scroll_cb, NULL);
            } else {
                g_pending_scroll_x = x;
                g_pending_scroll_y = y;
                g_pending_scroll_dx += dx;
                g_pending_scroll_dy += dy;
            }
        }
    } else if (strncmp(line, "KEY ", 4) == 0) {
        unsigned ks = 0, hw = 0;
        if (sscanf(line + 4, "%u %u", &ks, &hw) >= 1 && tab) {
            dispatch_key_press(tab, ks, hw);
        }
    } else if (strncmp(line, "TEXT ", 5) == 0) {
        if (tab && tab->view) {
            const char *txt = line + 5;
            GString *js = g_string_new(
                "(function(s){var e=document.activeElement;"
                "while(e&&e.shadowRoot&&e.shadowRoot.activeElement)e=e.shadowRoot.activeElement;"
                "if(!e)return;"
                "if(e.tagName==='INPUT'||e.tagName==='TEXTAREA'){"
                "var st=e.selectionStart??e.value.length,en=e.selectionEnd??e.value.length;"
                "e.value=e.value.slice(0,st)+s+e.value.slice(en);"
                "e.selectionStart=e.selectionEnd=st+s.length;"
                "e.dispatchEvent(new Event('input',{bubbles:true}));"
                "}else if(e.isContentEditable){document.execCommand('insertText',false,s);}})('");
            for (const char *p = txt; *p; p++) {
                if (*p == '\'' || *p == '\\') { g_string_append_c(js, '\\'); g_string_append_c(js, *p); }
                else if (*p == '\n') g_string_append(js, "\\n");
                else g_string_append_c(js, *p);
            }
            g_string_append(js, "');");
            webkit_web_view_evaluate_javascript(tab->view, js->str, -1, NULL, NULL, NULL, NULL, NULL);
            g_string_free(js, TRUE);
        }
    } else if (strcmp(line, "BACKSPACE") == 0) {
        if (tab) dispatch_key_press(tab, 0xFF08, 14);
    } else if (strcmp(line, "ENTER") == 0) {
        if (tab) {
            dispatch_key_press(tab, 0xFF0D, 28);
            send_line("EDITABLE\t0");
        }
    } else if (strcmp(line, "BLUR") == 0) {
        if (tab && tab->view) {
            webkit_web_view_evaluate_javascript(
                tab->view, "if(document.activeElement&&document.activeElement.blur)document.activeElement.blur();",
                -1, NULL, NULL, NULL, NULL, NULL);
        }
        send_line("EDITABLE\t0");
    } else if (strncmp(line, "ZOOM ", 5) == 0) {
        double z = atof(line + 5);
        if (z < 0.5) z = 0.5;
        if (z > 2.5) z = 2.5;
        g_zoom = z;
        for (int i = 0; i < g_tab_count; i++) {
            if (g_tabs[i] && g_tabs[i]->view) webkit_web_view_set_zoom_level(g_tabs[i]->view, g_zoom);
        }
    } else if (strncmp(line, "DARK ", 5) == 0) {
        bool dk = (atoi(line + 5) != 0);
        if (dk != g_dark_mode) {
            g_dark_mode = dk;
            webkit_user_content_manager_remove_all_style_sheets(g_ucm);
            if (g_dark_mode) {
                WebKitUserStyleSheet *sheet = webkit_user_style_sheet_new(
                    DARK_CSS, WEBKIT_USER_CONTENT_INJECT_ALL_FRAMES,
                    WEBKIT_USER_STYLE_LEVEL_USER, NULL, NULL);
                webkit_user_content_manager_add_style_sheet(g_ucm, sheet);
                webkit_user_style_sheet_unref(sheet);
            }
        }
    } else if (strncmp(line, "DESKTOP ", 8) == 0) {
        g_desktop_mode = (atoi(line + 8) != 0);
        webkit_settings_set_user_agent(g_settings, g_desktop_mode ? UA_DESKTOP : UA_MOBILE);
        if (tab) webkit_web_view_reload(tab->view);
    } else if (strcmp(line, "CLEAR_DATA") == 0) {
        if (g_net_session) {
            WebKitWebsiteDataManager *wdm = webkit_network_session_get_website_data_manager(g_net_session);
            if (wdm) {
                webkit_website_data_manager_clear(wdm, WEBKIT_WEBSITE_DATA_ALL, 0, NULL, NULL, NULL);
            }
        }
    } else if (strncmp(line, "DIALOG_REPLY ", 13) == 0) {
        if (g_pending_dialog) {
            int ok = atoi(line + 13);
            const char *sp = strchr(line + 13, ' ');
            const char *txt = sp ? (sp + 1) : "";
            WebKitScriptDialogType dt = webkit_script_dialog_get_dialog_type(g_pending_dialog);
            if (dt == WEBKIT_SCRIPT_DIALOG_CONFIRM || dt == WEBKIT_SCRIPT_DIALOG_BEFORE_UNLOAD_CONFIRM) {
                webkit_script_dialog_confirm_set_confirmed(g_pending_dialog, ok != 0);
            } else if (dt == WEBKIT_SCRIPT_DIALOG_PROMPT) {
                webkit_script_dialog_prompt_set_text(g_pending_dialog, ok ? txt : NULL);
            }
            webkit_script_dialog_close(g_pending_dialog);
            webkit_script_dialog_unref(g_pending_dialog);
            g_pending_dialog = NULL;
        }
    } else if (strncmp(line, "FIND ", 5) == 0) {
        if (tab && tab->finder) {
            const char *q = line + 5;
            if (q[0]) {
                webkit_find_controller_search(tab->finder, q,
                    WEBKIT_FIND_OPTIONS_CASE_INSENSITIVE | WEBKIT_FIND_OPTIONS_WRAP_AROUND, 200);
                webkit_find_controller_count_matches(tab->finder, q,
                    WEBKIT_FIND_OPTIONS_CASE_INSENSITIVE, 200);
            } else {
                webkit_find_controller_search_finish(tab->finder);
            }
        }
    } else if (strcmp(line, "FIND_NEXT") == 0) {
        if (tab && tab->finder) webkit_find_controller_search_next(tab->finder);
    } else if (strcmp(line, "FIND_PREV") == 0) {
        if (tab && tab->finder) webkit_find_controller_search_previous(tab->finder);
    } else if (strcmp(line, "FIND_CLEAR") == 0) {
        if (tab && tab->finder) webkit_find_controller_search_finish(tab->finder);
    } else if (strncmp(line, "SEL_WORD ", 9) == 0) {
        int x = 0, y = 0;
        if (sscanf(line + 9, "%d %d", &x, &y) == 2 && tab && tab->view) {
            char js[2048];
            snprintf(js, sizeof(js),
                "(function(){try{var x=%d,y=%d;var el=document.elementFromPoint(x,y);"
                "var lk=el&&el.closest?el.closest('a[href]'):null;"
                "var lu=lk?(lk.href||''):'';var lt=lk?(lk.innerText||lk.textContent||'').trim().slice(0,140):'';"
                "var ed=false;if(el){var tg=(el.tagName||'').toUpperCase();"
                "ed=!!el.isContentEditable||tg==='TEXTAREA'||(tg==='INPUT'&&!/^(button|submit|reset|checkbox|radio|hidden|file|image|range|color)$/i.test(el.type||'text'));}"
                "var txt='',tp=y-16,bt=y+16;"
                "var r=document.caretRangeFromPoint?document.caretRangeFromPoint(x,y):null;"
                "if(r){var s=window.getSelection();s.removeAllRanges();s.addRange(r);"
                "try{s.modify('move','backward','word');s.modify('extend','forward','word');}catch(_){}"
                "txt=s.toString().trim();if(s.rangeCount>0){var rc=s.getRangeAt(0).getBoundingClientRect();"
                "if(rc&&rc.height>0){tp=rc.top;bt=rc.bottom;}}}"
                "return JSON.stringify({text:txt,linkUrl:lu,linkText:lt,editable:ed,top:tp,bottom:bt});"
                "}catch(_){return '';}})()", x, y);
            webkit_web_view_evaluate_javascript(tab->view, js, -1, NULL, NULL, NULL, on_js_str_reply, (gpointer)"SEL");
        }
    } else if (strcmp(line, "SEL_EXPAND") == 0) {
        if (tab && tab->view) {
            const char *js =
                "(function(){try{var s=window.getSelection();if(!s||s.rangeCount===0)return '';"
                "var r=s.getRangeAt(0);var el=r.commonAncestorContainer;if(el&&el.nodeType===3)el=el.parentElement;"
                "var blk=el&&el.closest?(el.closest('p,li,h1,h2,h3,h4,blockquote,td,th,div,article,section')||el):el;"
                "var nr=document.createRange();nr.selectNodeContents(blk);s.removeAllRanges();s.addRange(nr);"
                "var rc=nr.getBoundingClientRect();"
                "return JSON.stringify({text:s.toString().trim().slice(0,4000),linkUrl:'',linkText:'',editable:false,top:rc.top,bottom:rc.bottom});"
                "}catch(_){return '';}})()";
            webkit_web_view_evaluate_javascript(tab->view, js, -1, NULL, NULL, NULL, on_js_str_reply, (gpointer)"SEL");
        }
    } else if (strcmp(line, "SEL_ALL") == 0) {
        if (tab && tab->view) {
            const char *js =
                "(function(){try{document.execCommand('selectAll');"
                "return JSON.stringify({text:window.getSelection().toString().trim().slice(0,4000),linkUrl:'',linkText:'',editable:false,top:80,bottom:140});"
                "}catch(_){return '';}})()";
            webkit_web_view_evaluate_javascript(tab->view, js, -1, NULL, NULL, NULL, on_js_str_reply, (gpointer)"SEL");
        }
    } else if (strcmp(line, "SEL_CLEAR") == 0) {
        if (tab && tab->view) {
            webkit_web_view_evaluate_javascript(tab->view, "window.getSelection().removeAllRanges();", -1, NULL, NULL, NULL, NULL, NULL);
        }
    } else if (strcmp(line, "DIAG") == 0) {
        if (tab && tab->view) {
            webkit_web_view_evaluate_javascript(
                tab->view, "(document.body&&document.body.innerText?document.body.innerText.slice(0,500):'')",
                -1, NULL, NULL, NULL, on_js_str_reply, (gpointer)"DIAG");
        }
    } else if (strncmp(line, "NEW_TAB ", 8) == 0) {
        create_tab(line + 8);
    } else if (strncmp(line, "SWITCH_TAB ", 11) == 0) {
        switch_tab(atoi(line + 11));
    } else if (strncmp(line, "CLOSE_TAB ", 10) == 0) {
        close_tab(atoi(line + 10));
    } else if (strncmp(line, "CLOSE_ALL ", 10) == 0) {
        close_all_tabs_except_new(line + 10);
    } else if (strcmp(line, "PING") == 0) {
        emit_state();
        emit_tabs();
    } else if (strcmp(line, "QUIT") == 0) {
        if (g_loop) g_main_loop_quit(g_loop);
    }
}

static gboolean on_client_data(GIOChannel *chan, GIOCondition cond, gpointer data) {
    (void)chan; (void)data;
    if (cond & (G_IO_HUP | G_IO_ERR)) {
        if (g_cli_watch) { g_source_remove(g_cli_watch); g_cli_watch = 0; }
        if (g_cli_chan) { g_io_channel_unref(g_cli_chan); g_cli_chan = NULL; }
        if (g_cli_fd >= 0) { close(g_cli_fd); g_cli_fd = -1; }
        return FALSE;
    }
    char buf[4096];
    ssize_t n = recv(g_cli_fd, buf, sizeof(buf), MSG_DONTWAIT);
    if (n <= 0) {
        if (n == 0 || (errno != EAGAIN && errno != EWOULDBLOCK)) {
            if (g_cli_watch) { g_source_remove(g_cli_watch); g_cli_watch = 0; }
            if (g_cli_chan) { g_io_channel_unref(g_cli_chan); g_cli_chan = NULL; }
            if (g_cli_fd >= 0) { close(g_cli_fd); g_cli_fd = -1; }
            return FALSE;
        }
        return TRUE;
    }
    g_string_append_len(g_cli_rx, buf, n);
    char *nl;
    while ((nl = strchr(g_cli_rx->str, '\n')) != NULL) {
        size_t pos = (size_t)(nl - g_cli_rx->str);
        char *cmd = g_strndup(g_cli_rx->str, pos);
        g_string_erase(g_cli_rx, 0, (gssize)(pos + 1));
        handle_command(cmd);
        g_free(cmd);
    }
    return TRUE;
}

static gboolean on_server_accept(GIOChannel *chan, GIOCondition cond, gpointer data) {
    (void)chan; (void)cond; (void)data;
    int fd = accept(g_srv_fd, NULL, NULL);
    if (fd < 0) return TRUE;
    if (g_cli_fd >= 0) {
        if (g_cli_watch) { g_source_remove(g_cli_watch); g_cli_watch = 0; }
        if (g_cli_chan) { g_io_channel_unref(g_cli_chan); g_cli_chan = NULL; }
        close(g_cli_fd);
    }
    g_cli_fd = fd;
    g_string_truncate(g_cli_rx, 0);
    g_cli_chan = g_io_channel_unix_new(g_cli_fd);
    g_cli_watch = g_io_add_watch(g_cli_chan, G_IO_IN | G_IO_HUP | G_IO_ERR, on_client_data, NULL);
    emit_state();
    emit_tabs();
    return TRUE;
}

static bool init_socket(const char *sock_path) {
    unlink(sock_path);
    g_srv_fd = socket(AF_UNIX, SOCK_STREAM | SOCK_NONBLOCK, 0);
    if (g_srv_fd < 0) return false;
    struct sockaddr_un addr;
    memset(&addr, 0, sizeof(addr));
    addr.sun_family = AF_UNIX;
    snprintf(addr.sun_path, sizeof(addr.sun_path), "%s", sock_path);
    if (bind(g_srv_fd, (struct sockaddr *)&addr, sizeof(addr)) != 0) return false;
    chmod(sock_path, 0666);
    if (listen(g_srv_fd, 4) != 0) return false;
    g_cli_rx = g_string_new(NULL);
    GIOChannel *ch = g_io_channel_unix_new(g_srv_fd);
    g_io_add_watch(ch, G_IO_IN, on_server_accept, NULL);
    g_io_channel_unref(ch);
    return true;
}

int main(int argc, char **argv) {
    const char *start_url = (argc > 1 && argv[1][0]) ? argv[1] : "https://www.google.nl";
    if (argc > 2) g_view_w = (uint32_t)atoi(argv[2]);
    if (argc > 3) g_view_h = (uint32_t)atoi(argv[3]);
    if (argc > 4) g_scale = (float)atof(argv[4]);
    if (g_view_w < 160 || g_view_w > 1920) g_view_w = 400;
    if (g_view_h < 160 || g_view_h > 1920) g_view_h = 640;
    if (g_scale < 0.5f || g_scale > 4.0f) g_scale = 2.0f;

    const char *fb_path = getenv("WPO_WPE_FB");
    if (!fb_path || !fb_path[0]) fb_path = "/dev/shm/lumos-wpe.fb";
    const char *sock_path = getenv("WPO_WPE_SOCK");
    if (!sock_path || !sock_path[0]) sock_path = "/tmp/lumos-wpe.sock";
    const char *data_dir = getenv("WPO_WPE_DATA");
    if (!data_dir || !data_dir[0]) data_dir = "/data/lumos/wpe-data";
    const char *cache_dir = getenv("WPO_WPE_CACHE");
    if (!cache_dir || !cache_dir[0]) cache_dir = "/data/lumos/wpe-cache";

    g_mkdir_with_parents(data_dir, 0755);
    g_mkdir_with_parents(cache_dir, 0755);

    if (!init_shm_fb(fb_path)) return 2;
    if (!init_socket(sock_path)) {
        fprintf(stderr, "[wpo-wpe] init_socket(%s) failed: %s\n", sock_path, strerror(errno));
        return 3;
    }

    wpe_loader_init("libWPEBackend-fdo-1.0.so.1");
    if (!try_init_hardware_egl()) {
        wpe_fdo_initialize_shm();
        snprintf(g_renderer_name, sizeof(g_renderer_name), "SHM-Skia");
    }
    fprintf(stderr, "[wpo-wpe] Ready: %ux%u@%.2fx renderer=%s url=%s\n",
            g_view_w, g_view_h, g_scale, g_renderer_name, start_url);

    WebKitWebContext *def_ctx = webkit_web_context_get_default();
    if (def_ctx) {
        webkit_web_context_set_cache_model(def_ctx, WEBKIT_CACHE_MODEL_WEB_BROWSER);
    }

    g_net_session = webkit_network_session_new(data_dir, cache_dir);
    WebKitCookieManager *cm = webkit_network_session_get_cookie_manager(g_net_session);
    char cookie_path[512];
    snprintf(cookie_path, sizeof(cookie_path), "%s/cookies.sqlite", data_dir);
    webkit_cookie_manager_set_persistent_storage(cm, cookie_path, WEBKIT_COOKIE_PERSISTENT_STORAGE_SQLITE);
    webkit_cookie_manager_set_accept_policy(cm, WEBKIT_COOKIE_POLICY_ACCEPT_NO_THIRD_PARTY);

    g_settings = webkit_settings_new_with_settings(
        "enable-javascript", TRUE,
        "enable-smooth-scrolling", FALSE,
        "enable-page-cache", TRUE,
        "enable-dns-prefetching", TRUE,
        "enable-webgl", g_use_egl ? TRUE : FALSE,
        "enable-accelerated-2d-canvas", g_use_egl ? TRUE : FALSE,
        "enable-media-stream", FALSE,
        "enable-developer-extras", FALSE,
#ifdef WEBKIT_HARDWARE_ACCELERATION_POLICY_NEVER
        "hardware-acceleration-policy", g_use_egl ? WEBKIT_HARDWARE_ACCELERATION_POLICY_ALWAYS : WEBKIT_HARDWARE_ACCELERATION_POLICY_NEVER,
#endif
        "user-agent", UA_MOBILE,
        NULL);
    g_ucm = webkit_user_content_manager_new();

    if (!create_tab(start_url)) return 4;

    g_loop = g_main_loop_new(NULL, FALSE);
    g_main_loop_run(g_loop);
    g_main_loop_unref(g_loop);
    return 0;
}
