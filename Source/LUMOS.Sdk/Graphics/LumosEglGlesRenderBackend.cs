using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace LUMOS.Sdk;

/// <summary>
/// Hardware-agnostic OpenGL ES 2.0+ rendering backend using standard Linux DRM render nodes,
/// GBM, EGL, and OpenGL ES 2.0 (dynamically loaded via NativeLibrary with zero link-time Mesa
/// dependencies). Runs identically across high-end and entry-level mobile GPUs.
/// </summary>
public sealed unsafe class LumosEglGlesRenderBackend : ILumosRenderBackend
{
    // EGL constants
    private const UInt32 EGL_PLATFORM_GBM_KHR = 0x31D7;
    private const UInt32 EGL_OPENGL_ES_API = 0x30A0;
    private const Int32 EGL_RENDERABLE_TYPE = 0x3040;
    private const Int32 EGL_OPENGL_ES2_BIT = 0x0004;
    private const Int32 EGL_SURFACE_TYPE = 0x3033;
    private const Int32 EGL_PBUFFER_BIT = 0x0001;
    private const Int32 EGL_RED_SIZE = 0x3024;
    private const Int32 EGL_GREEN_SIZE = 0x3023;
    private const Int32 EGL_BLUE_SIZE = 0x3022;
    private const Int32 EGL_ALPHA_SIZE = 0x3021;
    private const Int32 EGL_WIDTH = 0x3057;
    private const Int32 EGL_HEIGHT = 0x3056;
    private const Int32 EGL_CONTEXT_CLIENT_VERSION = 0x3098;
    private const Int32 EGL_NONE = 0x3038;

    // OpenGL ES 2.0 constants
    private const UInt32 GL_TRIANGLES = 0x0004;
    private const UInt32 GL_TRIANGLE_STRIP = 0x0005;
    private const UInt32 GL_SRC_ALPHA = 0x0302;
    private const UInt32 GL_ONE_MINUS_SRC_ALPHA = 0x0303;
    private const UInt32 GL_BLEND = 0x0BE2;
    private const UInt32 GL_SCISSOR_TEST = 0x0C11;
    private const UInt32 GL_PACK_ALIGNMENT = 0x0D05;
    private const UInt32 GL_UNPACK_ALIGNMENT = 0x0CF5;
    private const UInt32 GL_MAX_TEXTURE_SIZE = 0x0D33;
    private const UInt32 GL_TEXTURE_2D = 0x0DE1;
    private const UInt32 GL_UNSIGNED_BYTE = 0x1401;
    private const UInt32 GL_FLOAT = 0x1406;
    private const UInt32 GL_RGBA = 0x1908;
    private const UInt32 GL_VENDOR = 0x1F00;
    private const UInt32 GL_RENDERER = 0x1F01;
    private const UInt32 GL_VERSION = 0x1F02;
    private const UInt32 GL_NEAREST = 0x2600;
    private const UInt32 GL_LINEAR = 0x2601;
    private const UInt32 GL_TEXTURE_MAG_FILTER = 0x2800;
    private const UInt32 GL_TEXTURE_MIN_FILTER = 0x2801;
    private const UInt32 GL_TEXTURE_WRAP_S = 0x2802;
    private const UInt32 GL_TEXTURE_WRAP_T = 0x2803;
    private const UInt32 GL_CLAMP_TO_EDGE = 0x812F;
    private const UInt32 GL_TEXTURE0 = 0x84C0;
    private const UInt32 GL_FRAGMENT_SHADER = 0x8B30;
    private const UInt32 GL_VERTEX_SHADER = 0x8B31;
    private const UInt32 GL_COMPILE_STATUS = 0x8B81;
    private const UInt32 GL_LINK_STATUS = 0x8B82;
    private const UInt32 GL_COLOR_BUFFER_BIT = 0x00004000;
    private const UInt32 GL_FRAMEBUFFER = 0x8D40;
    private const UInt32 GL_COLOR_ATTACHMENT0 = 0x8CE0;
    private const UInt32 GL_FRAMEBUFFER_COMPLETE = 0x8CD5;

    // Loaded native libraries & function pointers (AOT-safe unmanaged delegates, zero runtime stub generation)
    private IntPtr _libGbm;
    private IntPtr _libEgl;
    private IntPtr _libGles;

    private delegate* unmanaged[Cdecl]<Int32, IntPtr> _gbmCreateDevice;
    private delegate* unmanaged[Cdecl]<IntPtr, void> _gbmDeviceDestroy;

    private delegate* unmanaged[Cdecl]<IntPtr, IntPtr> _eglGetDisplay;
    private delegate* unmanaged[Cdecl]<UInt32, IntPtr, Int32*, IntPtr> _eglGetPlatformDisplay;
    private delegate* unmanaged[Cdecl]<IntPtr, Int32*, Int32*, UInt32> _eglInitialize;
    private delegate* unmanaged[Cdecl]<IntPtr, UInt32> _eglTerminate;
    private delegate* unmanaged[Cdecl]<UInt32, UInt32> _eglBindAPI;
    private delegate* unmanaged[Cdecl]<IntPtr, Int32*, IntPtr*, Int32, Int32*, UInt32> _eglChooseConfig;
    private delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, Int32*, IntPtr> _eglCreateContext;
    private delegate* unmanaged[Cdecl]<IntPtr, IntPtr, UInt32> _eglDestroyContext;
    private delegate* unmanaged[Cdecl]<IntPtr, IntPtr, Int32*, IntPtr> _eglCreatePbufferSurface;
    private delegate* unmanaged[Cdecl]<IntPtr, IntPtr, UInt32> _eglDestroySurface;
    private delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, UInt32> _eglMakeCurrent;
    private delegate* unmanaged[Cdecl]<Byte*, IntPtr> _eglGetProcAddress;

    private delegate* unmanaged[Cdecl]<UInt32, Byte*> _glGetString;
    private delegate* unmanaged[Cdecl]<UInt32, Int32*, void> _glGetIntegerv;
    private delegate* unmanaged[Cdecl]<UInt32, Int32, void> _glPixelStorei;
    private delegate* unmanaged[Cdecl]<Int32, UInt32*, void> _glGenFramebuffers;
    private delegate* unmanaged[Cdecl]<Int32, UInt32*, void> _glDeleteFramebuffers;
    private delegate* unmanaged[Cdecl]<UInt32, UInt32, void> _glBindFramebuffer;
    private delegate* unmanaged[Cdecl]<UInt32, UInt32, UInt32, UInt32, Int32, void> _glFramebufferTexture2D;
    private delegate* unmanaged[Cdecl]<UInt32, UInt32> _glCheckFramebufferStatus;
    private delegate* unmanaged[Cdecl]<Int32, UInt32*, void> _glGenTextures;
    private delegate* unmanaged[Cdecl]<Int32, UInt32*, void> _glDeleteTextures;
    private delegate* unmanaged[Cdecl]<UInt32, UInt32, void> _glBindTexture;
    private delegate* unmanaged[Cdecl]<UInt32, void> _glActiveTexture;
    private delegate* unmanaged[Cdecl]<UInt32, UInt32, Int32, void> _glTexParameteri;
    private delegate* unmanaged[Cdecl]<UInt32, Int32, Int32, Int32, Int32, Int32, UInt32, UInt32, void*, void> _glTexImage2D;
    private delegate* unmanaged[Cdecl]<UInt32, Int32, Int32, Int32, Int32, Int32, UInt32, UInt32, void*, void> _glTexSubImage2D;
    private delegate* unmanaged[Cdecl]<Int32, Int32, Int32, Int32, void> _glViewport;
    private delegate* unmanaged[Cdecl]<Int32, Int32, Int32, Int32, void> _glScissor;
    private delegate* unmanaged[Cdecl]<UInt32, void> _glEnable;
    private delegate* unmanaged[Cdecl]<UInt32, void> _glDisable;
    private delegate* unmanaged[Cdecl]<UInt32, UInt32, void> _glBlendFunc;
    private delegate* unmanaged[Cdecl]<Single, Single, Single, Single, void> _glClearColor;
    private delegate* unmanaged[Cdecl]<UInt32, void> _glClear;
    private delegate* unmanaged[Cdecl]<UInt32, UInt32> _glCreateShader;
    private delegate* unmanaged[Cdecl]<UInt32, Int32, Byte**, Int32*, void> _glShaderSource;
    private delegate* unmanaged[Cdecl]<UInt32, void> _glCompileShader;
    private delegate* unmanaged[Cdecl]<UInt32, UInt32, Int32*, void> _glGetShaderiv;
    private delegate* unmanaged[Cdecl]<UInt32, void> _glDeleteShader;
    private delegate* unmanaged[Cdecl]<UInt32> _glCreateProgram;
    private delegate* unmanaged[Cdecl]<UInt32, UInt32, void> _glAttachShader;
    private delegate* unmanaged[Cdecl]<UInt32, UInt32, Byte*, void> _glBindAttribLocation;
    private delegate* unmanaged[Cdecl]<UInt32, void> _glLinkProgram;
    private delegate* unmanaged[Cdecl]<UInt32, UInt32, Int32*, void> _glGetProgramiv;
    private delegate* unmanaged[Cdecl]<UInt32, void> _glDeleteProgram;
    private delegate* unmanaged[Cdecl]<UInt32, void> _glUseProgram;
    private delegate* unmanaged[Cdecl]<UInt32, Byte*, Int32> _glGetUniformLocation;
    private delegate* unmanaged[Cdecl]<Int32, Int32, void> _glUniform1i;
    private delegate* unmanaged[Cdecl]<Int32, Single, void> _glUniform1f;
    private delegate* unmanaged[Cdecl]<Int32, Single, Single, Single, Single, void> _glUniform4f;
    private delegate* unmanaged[Cdecl]<UInt32, void> _glEnableVertexAttribArray;
    private delegate* unmanaged[Cdecl]<UInt32, void> _glDisableVertexAttribArray;
    private delegate* unmanaged[Cdecl]<UInt32, Int32, UInt32, Byte, Int32, void*, void> _glVertexAttribPointer;
    private delegate* unmanaged[Cdecl]<UInt32, Int32, Int32, void> _glDrawArrays;
    private delegate* unmanaged[Cdecl]<Int32, Int32, Int32, Int32, UInt32, UInt32, void*, void> _glReadPixels;
    private delegate* unmanaged[Cdecl]<void> _glFinish;

    private Int32 _drmFd = -1;
    private IntPtr _gbmDev;
    private IntPtr _eglDpy;
    private IntPtr _eglCtx;
    private IntPtr _eglSurface;
    private Int32 _ownerThreadId;
    private Boolean _disposed;

    private UInt32 _fbo;
    private UInt32 _fboTex;

    private UInt32 _texProg;
    private Int32 _uTexSampler = -1;
    private Int32 _uTexShade = -1;
    private Int32 _uTexDim = -1;

    private UInt32 _solidProg;
    private Int32 _uSolidColor = -1;

    private UInt32[] _readbackRowScratch = [];
    private LumosSoftwareRenderBackend? _zeroReadbackDelegate;

    public LumosRenderBackendInfo Info { get; private set; }
    public Int32 SurfaceWidth { get; private set; }
    public Int32 SurfaceHeight { get; private set; }

    private LumosEglGlesRenderBackend()
    {
        Info = new LumosRenderBackendInfo(
            LumosRenderBackendKind.OpenGlEs, true, "OpenGL ES", "drm", "GPU", "Unknown", "OpenGL ES 2.0", String.Empty, 2048, true);
    }

    public static Boolean TryCreate(Int32 width, Int32 height, out LumosEglGlesRenderBackend? backend, out String diagnostic)
    {
        backend = null;
        if (!OperatingSystem.IsLinux())
        {
            diagnostic = "Not Linux";
            return false;
        }

        String? renderNode = DiscoverRenderNode();
        if (String.IsNullOrEmpty(renderNode))
        {
            diagnostic = "No /dev/dri/renderD* node present";
            return false;
        }

        LumosEglGlesRenderBackend instance = new();
        try
        {
            if (!instance.Initialize(renderNode, width, height, out diagnostic))
            {
                instance.Dispose();
                return false;
            }

            backend = instance;
            return true;
        }
        catch (Exception ex)
        {
            diagnostic = ex.Message;
            instance.Dispose();
            return false;
        }
    }

    private static String? DiscoverRenderNode()
    {
        String? envNode = Environment.GetEnvironmentVariable("LUMOS_DRM_NODE")
            ?? Environment.GetEnvironmentVariable("WPO_DRM_NODE");
        if (!String.IsNullOrWhiteSpace(envNode) && File.Exists(envNode.Trim()))
        {
            return envNode.Trim();
        }

        for (Int32 idx = 128; idx <= 135; idx++)
        {
            String candidate = $"/dev/dri/renderD{idx}";
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static String ReadDrmDriverName(String renderNodePath)
    {
        try
        {
            String nodeName = Path.GetFileName(renderNodePath);
            String uevent = $"/sys/class/drm/{nodeName}/device/uevent";
            if (File.Exists(uevent))
            {
                foreach (String line in File.ReadAllLines(uevent))
                {
                    if (line.StartsWith("DRIVER=", StringComparison.Ordinal))
                    {
                        return line[7..].Trim();
                    }
                }
            }
        }
        catch { }

        return "drm";
    }

    private Boolean LoadNativeLibraries(out String error)
    {
        error = String.Empty;
        if (!TryLoadAny(["libgbm.so.1", "libgbm.so"], out _libGbm))
        {
            error = "libgbm.so.1 not found";
            return false;
        }

        if (!TryLoadAny(["libEGL.so.1", "libEGL.so"], out _libEgl))
        {
            error = "libEGL.so.1 not found";
            return false;
        }

        if (!TryLoadAny(["libGLESv2.so.2", "libGLESv2.so"], out _libGles))
        {
            error = "libGLESv2.so.2 not found";
            return false;
        }

        if (!TrySym(_libGbm, "gbm_create_device", out IntPtr pGbmCreate) ||
            !TrySym(_libGbm, "gbm_device_destroy", out IntPtr pGbmDestroy) ||
            !TrySym(_libEgl, "eglGetDisplay", out IntPtr pEglGetDisplay) ||
            !TrySym(_libEgl, "eglInitialize", out IntPtr pEglInit) ||
            !TrySym(_libEgl, "eglTerminate", out IntPtr pEglTerm) ||
            !TrySym(_libEgl, "eglBindAPI", out IntPtr pEglBindApi) ||
            !TrySym(_libEgl, "eglChooseConfig", out IntPtr pEglChooseCfg) ||
            !TrySym(_libEgl, "eglCreateContext", out IntPtr pEglCreateCtx) ||
            !TrySym(_libEgl, "eglDestroyContext", out IntPtr pEglDestroyCtx) ||
            !TrySym(_libEgl, "eglCreatePbufferSurface", out IntPtr pEglCreatePbuf) ||
            !TrySym(_libEgl, "eglDestroySurface", out IntPtr pEglDestroySurf) ||
            !TrySym(_libEgl, "eglMakeCurrent", out IntPtr pEglMakeCur) ||
            !TrySym(_libEgl, "eglGetProcAddress", out IntPtr pEglGetProc))
        {
            error = "Required GBM/EGL exports missing";
            return false;
        }

        _gbmCreateDevice = (delegate* unmanaged[Cdecl]<Int32, IntPtr>)pGbmCreate;
        _gbmDeviceDestroy = (delegate* unmanaged[Cdecl]<IntPtr, void>)pGbmDestroy;
        _eglGetDisplay = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr>)pEglGetDisplay;
        _eglInitialize = (delegate* unmanaged[Cdecl]<IntPtr, Int32*, Int32*, UInt32>)pEglInit;
        _eglTerminate = (delegate* unmanaged[Cdecl]<IntPtr, UInt32>)pEglTerm;
        _eglBindAPI = (delegate* unmanaged[Cdecl]<UInt32, UInt32>)pEglBindApi;
        _eglChooseConfig = (delegate* unmanaged[Cdecl]<IntPtr, Int32*, IntPtr*, Int32, Int32*, UInt32>)pEglChooseCfg;
        _eglCreateContext = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, Int32*, IntPtr>)pEglCreateCtx;
        _eglDestroyContext = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, UInt32>)pEglDestroyCtx;
        _eglCreatePbufferSurface = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, Int32*, IntPtr>)pEglCreatePbuf;
        _eglDestroySurface = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, UInt32>)pEglDestroySurf;
        _eglMakeCurrent = (delegate* unmanaged[Cdecl]<IntPtr, IntPtr, IntPtr, IntPtr, UInt32>)pEglMakeCur;
        _eglGetProcAddress = (delegate* unmanaged[Cdecl]<Byte*, IntPtr>)pEglGetProc;

        IntPtr pPlat = GetEglProc("eglGetPlatformDisplayEXT");
        if (pPlat == IntPtr.Zero) pPlat = GetEglProc("eglGetPlatformDisplay");
        if (pPlat != IntPtr.Zero)
        {
            _eglGetPlatformDisplay = (delegate* unmanaged[Cdecl]<UInt32, IntPtr, Int32*, IntPtr>)pPlat;
        }

        if (!TrySym(_libGles, "glGetString", out IntPtr pGlGetString) ||
            !TrySym(_libGles, "glGetIntegerv", out IntPtr pGlGetIntegerv) ||
            !TrySym(_libGles, "glPixelStorei", out IntPtr pGlPixelStorei) ||
            !TrySym(_libGles, "glGenFramebuffers", out IntPtr pGlGenFb) ||
            !TrySym(_libGles, "glDeleteFramebuffers", out IntPtr pGlDelFb) ||
            !TrySym(_libGles, "glBindFramebuffer", out IntPtr pGlBindFb) ||
            !TrySym(_libGles, "glFramebufferTexture2D", out IntPtr pGlFbTex) ||
            !TrySym(_libGles, "glCheckFramebufferStatus", out IntPtr pGlCheckFb) ||
            !TrySym(_libGles, "glGenTextures", out IntPtr pGlGenTex) ||
            !TrySym(_libGles, "glDeleteTextures", out IntPtr pGlDelTex) ||
            !TrySym(_libGles, "glBindTexture", out IntPtr pGlBindTex) ||
            !TrySym(_libGles, "glActiveTexture", out IntPtr pGlActTex) ||
            !TrySym(_libGles, "glTexParameteri", out IntPtr pGlTexParam) ||
            !TrySym(_libGles, "glTexImage2D", out IntPtr pGlTexImg) ||
            !TrySym(_libGles, "glTexSubImage2D", out IntPtr pGlTexSubImg) ||
            !TrySym(_libGles, "glViewport", out IntPtr pGlViewport) ||
            !TrySym(_libGles, "glScissor", out IntPtr pGlScissor) ||
            !TrySym(_libGles, "glEnable", out IntPtr pGlEnable) ||
            !TrySym(_libGles, "glDisable", out IntPtr pGlDisable) ||
            !TrySym(_libGles, "glBlendFunc", out IntPtr pGlBlendFunc) ||
            !TrySym(_libGles, "glClearColor", out IntPtr pGlClearColor) ||
            !TrySym(_libGles, "glClear", out IntPtr pGlClear) ||
            !TrySym(_libGles, "glCreateShader", out IntPtr pGlCreateSh) ||
            !TrySym(_libGles, "glShaderSource", out IntPtr pGlShSrc) ||
            !TrySym(_libGles, "glCompileShader", out IntPtr pGlCompSh) ||
            !TrySym(_libGles, "glGetShaderiv", out IntPtr pGlGetSh) ||
            !TrySym(_libGles, "glDeleteShader", out IntPtr pGlDelSh) ||
            !TrySym(_libGles, "glCreateProgram", out IntPtr pGlCreateProg) ||
            !TrySym(_libGles, "glAttachShader", out IntPtr pGlAttachSh) ||
            !TrySym(_libGles, "glBindAttribLocation", out IntPtr pGlBindAttr) ||
            !TrySym(_libGles, "glLinkProgram", out IntPtr pGlLinkProg) ||
            !TrySym(_libGles, "glGetProgramiv", out IntPtr pGlGetProg) ||
            !TrySym(_libGles, "glDeleteProgram", out IntPtr pGlDelProg) ||
            !TrySym(_libGles, "glUseProgram", out IntPtr pGlUseProg) ||
            !TrySym(_libGles, "glGetUniformLocation", out IntPtr pGlGetUni) ||
            !TrySym(_libGles, "glUniform1i", out IntPtr pGlUni1i) ||
            !TrySym(_libGles, "glUniform1f", out IntPtr pGlUni1f) ||
            !TrySym(_libGles, "glUniform4f", out IntPtr pGlUni4f) ||
            !TrySym(_libGles, "glEnableVertexAttribArray", out IntPtr pGlEnAttr) ||
            !TrySym(_libGles, "glDisableVertexAttribArray", out IntPtr pGlDisAttr) ||
            !TrySym(_libGles, "glVertexAttribPointer", out IntPtr pGlAttrPtr) ||
            !TrySym(_libGles, "glDrawArrays", out IntPtr pGlDraw) ||
            !TrySym(_libGles, "glReadPixels", out IntPtr pGlReadPx) ||
            !TrySym(_libGles, "glFinish", out IntPtr pGlFinish))
        {
            error = "Required GLES2 exports missing";
            return false;
        }

        _glGetString = (delegate* unmanaged[Cdecl]<UInt32, Byte*>)pGlGetString;
        _glGetIntegerv = (delegate* unmanaged[Cdecl]<UInt32, Int32*, void>)pGlGetIntegerv;
        _glPixelStorei = (delegate* unmanaged[Cdecl]<UInt32, Int32, void>)pGlPixelStorei;
        _glGenFramebuffers = (delegate* unmanaged[Cdecl]<Int32, UInt32*, void>)pGlGenFb;
        _glDeleteFramebuffers = (delegate* unmanaged[Cdecl]<Int32, UInt32*, void>)pGlDelFb;
        _glBindFramebuffer = (delegate* unmanaged[Cdecl]<UInt32, UInt32, void>)pGlBindFb;
        _glFramebufferTexture2D = (delegate* unmanaged[Cdecl]<UInt32, UInt32, UInt32, UInt32, Int32, void>)pGlFbTex;
        _glCheckFramebufferStatus = (delegate* unmanaged[Cdecl]<UInt32, UInt32>)pGlCheckFb;
        _glGenTextures = (delegate* unmanaged[Cdecl]<Int32, UInt32*, void>)pGlGenTex;
        _glDeleteTextures = (delegate* unmanaged[Cdecl]<Int32, UInt32*, void>)pGlDelTex;
        _glBindTexture = (delegate* unmanaged[Cdecl]<UInt32, UInt32, void>)pGlBindTex;
        _glActiveTexture = (delegate* unmanaged[Cdecl]<UInt32, void>)pGlActTex;
        _glTexParameteri = (delegate* unmanaged[Cdecl]<UInt32, UInt32, Int32, void>)pGlTexParam;
        _glTexImage2D = (delegate* unmanaged[Cdecl]<UInt32, Int32, Int32, Int32, Int32, Int32, UInt32, UInt32, void*, void>)pGlTexImg;
        _glTexSubImage2D = (delegate* unmanaged[Cdecl]<UInt32, Int32, Int32, Int32, Int32, Int32, UInt32, UInt32, void*, void>)pGlTexSubImg;
        _glViewport = (delegate* unmanaged[Cdecl]<Int32, Int32, Int32, Int32, void>)pGlViewport;
        _glScissor = (delegate* unmanaged[Cdecl]<Int32, Int32, Int32, Int32, void>)pGlScissor;
        _glEnable = (delegate* unmanaged[Cdecl]<UInt32, void>)pGlEnable;
        _glDisable = (delegate* unmanaged[Cdecl]<UInt32, void>)pGlDisable;
        _glBlendFunc = (delegate* unmanaged[Cdecl]<UInt32, UInt32, void>)pGlBlendFunc;
        _glClearColor = (delegate* unmanaged[Cdecl]<Single, Single, Single, Single, void>)pGlClearColor;
        _glClear = (delegate* unmanaged[Cdecl]<UInt32, void>)pGlClear;
        _glCreateShader = (delegate* unmanaged[Cdecl]<UInt32, UInt32>)pGlCreateSh;
        _glShaderSource = (delegate* unmanaged[Cdecl]<UInt32, Int32, Byte**, Int32*, void>)pGlShSrc;
        _glCompileShader = (delegate* unmanaged[Cdecl]<UInt32, void>)pGlCompSh;
        _glGetShaderiv = (delegate* unmanaged[Cdecl]<UInt32, UInt32, Int32*, void>)pGlGetSh;
        _glDeleteShader = (delegate* unmanaged[Cdecl]<UInt32, void>)pGlDelSh;
        _glCreateProgram = (delegate* unmanaged[Cdecl]<UInt32>)pGlCreateProg;
        _glAttachShader = (delegate* unmanaged[Cdecl]<UInt32, UInt32, void>)pGlAttachSh;
        _glBindAttribLocation = (delegate* unmanaged[Cdecl]<UInt32, UInt32, Byte*, void>)pGlBindAttr;
        _glLinkProgram = (delegate* unmanaged[Cdecl]<UInt32, void>)pGlLinkProg;
        _glGetProgramiv = (delegate* unmanaged[Cdecl]<UInt32, UInt32, Int32*, void>)pGlGetProg;
        _glDeleteProgram = (delegate* unmanaged[Cdecl]<UInt32, void>)pGlDelProg;
        _glUseProgram = (delegate* unmanaged[Cdecl]<UInt32, void>)pGlUseProg;
        _glGetUniformLocation = (delegate* unmanaged[Cdecl]<UInt32, Byte*, Int32>)pGlGetUni;
        _glUniform1i = (delegate* unmanaged[Cdecl]<Int32, Int32, void>)pGlUni1i;
        _glUniform1f = (delegate* unmanaged[Cdecl]<Int32, Single, void>)pGlUni1f;
        _glUniform4f = (delegate* unmanaged[Cdecl]<Int32, Single, Single, Single, Single, void>)pGlUni4f;
        _glEnableVertexAttribArray = (delegate* unmanaged[Cdecl]<UInt32, void>)pGlEnAttr;
        _glDisableVertexAttribArray = (delegate* unmanaged[Cdecl]<UInt32, void>)pGlDisAttr;
        _glVertexAttribPointer = (delegate* unmanaged[Cdecl]<UInt32, Int32, UInt32, Byte, Int32, void*, void>)pGlAttrPtr;
        _glDrawArrays = (delegate* unmanaged[Cdecl]<UInt32, Int32, Int32, void>)pGlDraw;
        _glReadPixels = (delegate* unmanaged[Cdecl]<Int32, Int32, Int32, Int32, UInt32, UInt32, void*, void>)pGlReadPx;
        _glFinish = (delegate* unmanaged[Cdecl]<void>)pGlFinish;

        return true;
    }

    private static Boolean TryLoadAny(String[] names, out IntPtr handle)
    {
        foreach (String n in names)
        {
            if (NativeLibrary.TryLoad(n, out handle))
            {
                return true;
            }
        }

        handle = IntPtr.Zero;
        return false;
    }

    private static Boolean TrySym(IntPtr lib, String name, out IntPtr sym)
    {
        return NativeLibrary.TryGetExport(lib, name, out sym) && sym != IntPtr.Zero;
    }

    private IntPtr GetEglProc(String name)
    {
        Byte[] utf8 = Encoding.ASCII.GetBytes(name + "\0");
        fixed (Byte* ptr = utf8)
        {
            return _eglGetProcAddress(ptr);
        }
    }

    private Boolean Initialize(String renderNode, Int32 width, Int32 height, out String diagnostic)
    {
        if (!LoadNativeLibraries(out diagnostic))
        {
            return false;
        }

        _drmFd = NativeLinuxInterop.Open(renderNode, NativeLinuxInterop.O_RDWR);
        if (_drmFd < 0)
        {
            diagnostic = $"open({renderNode}) failed";
            return false;
        }

        _gbmDev = _gbmCreateDevice(_drmFd);
        if (_gbmDev == IntPtr.Zero)
        {
            diagnostic = $"gbm_create_device({renderNode}) failed";
            return false;
        }

        _eglDpy = _eglGetPlatformDisplay != null
            ? _eglGetPlatformDisplay(EGL_PLATFORM_GBM_KHR, _gbmDev, null)
            : _eglGetDisplay(_gbmDev);
        if (_eglDpy == IntPtr.Zero)
        {
            _eglDpy = _eglGetDisplay(_gbmDev);
        }

        Int32 maj = 0, min = 0;
        if (_eglDpy == IntPtr.Zero || _eglInitialize(_eglDpy, &maj, &min) == 0U)
        {
            diagnostic = "eglInitialize failed";
            return false;
        }

        _ = _eglBindAPI(EGL_OPENGL_ES_API);

        Int32* cfgAttrs = stackalloc Int32[]
        {
            EGL_RENDERABLE_TYPE, EGL_OPENGL_ES2_BIT,
            EGL_RED_SIZE, 8,
            EGL_GREEN_SIZE, 8,
            EGL_BLUE_SIZE, 8,
            EGL_ALPHA_SIZE, 8,
            EGL_NONE
        };
        IntPtr cfg = IntPtr.Zero;
        Int32 ncfg = 0;
        if (_eglChooseConfig(_eglDpy, cfgAttrs, &cfg, 1, &ncfg) == 0U || ncfg < 1)
        {
            Int32* fallbackAttrs = stackalloc Int32[]
            {
                EGL_RENDERABLE_TYPE, EGL_OPENGL_ES2_BIT,
                EGL_NONE
            };
            if (_eglChooseConfig(_eglDpy, fallbackAttrs, &cfg, 1, &ncfg) == 0U || ncfg < 1)
            {
                diagnostic = "eglChooseConfig failed";
                return false;
            }
        }

        Int32* ctxAttrs = stackalloc Int32[] { EGL_CONTEXT_CLIENT_VERSION, 2, EGL_NONE };
        _eglCtx = _eglCreateContext(_eglDpy, cfg, IntPtr.Zero, ctxAttrs);
        if (_eglCtx == IntPtr.Zero)
        {
            diagnostic = "eglCreateContext(GLES2) failed";
            return false;
        }

        // Prefer surfaceless EGL context; fall back to 1x1 pbuffer for older EGL 1.4 drivers.
        if (_eglMakeCurrent(_eglDpy, IntPtr.Zero, IntPtr.Zero, _eglCtx) == 0U)
        {
            Int32* pbufCfgAttrs = stackalloc Int32[]
            {
                EGL_SURFACE_TYPE, EGL_PBUFFER_BIT,
                EGL_RENDERABLE_TYPE, EGL_OPENGL_ES2_BIT,
                EGL_NONE
            };
            IntPtr pbufCfg = cfg;
            Int32 pbufN = 0;
            if (_eglChooseConfig(_eglDpy, pbufCfgAttrs, &pbufCfg, 1, &pbufN) != 0U && pbufN > 0)
            {
                cfg = pbufCfg;
            }

            Int32* pbufAttrs = stackalloc Int32[] { EGL_WIDTH, 1, EGL_HEIGHT, 1, EGL_NONE };
            _eglSurface = _eglCreatePbufferSurface(_eglDpy, cfg, pbufAttrs);
            if (_eglSurface == IntPtr.Zero || _eglMakeCurrent(_eglDpy, _eglSurface, _eglSurface, _eglCtx) == 0U)
            {
                diagnostic = "eglMakeCurrent failed";
                return false;
            }
        }

        _ownerThreadId = Environment.CurrentManagedThreadId;

        String renderer = ReadGlString(GL_RENDERER);
        String vendor = ReadGlString(GL_VENDOR);
        String glVersion = ReadGlString(GL_VERSION);
        String lowerRen = renderer.ToLowerInvariant();

        // Reject CPU-emulated software GL renderers so GPU-less devices/emulators use the fast direct software backend.
        Boolean forceGpu = String.Equals(Environment.GetEnvironmentVariable("LUMOS_RENDER_BACKEND"), "gpu", StringComparison.OrdinalIgnoreCase);
        if (!forceGpu &&
            (lowerRen.Contains("llvmpipe", StringComparison.Ordinal) ||
             lowerRen.Contains("softpipe", StringComparison.Ordinal) ||
             lowerRen.Contains("swrast", StringComparison.Ordinal)))
        {
            diagnostic = $"Software GL renderer '{renderer}' rejected in favor of direct software backend";
            return false;
        }

        Int32 maxTex = 2048;
        _glGetIntegerv(GL_MAX_TEXTURE_SIZE, &maxTex);
        if (maxTex < 256) maxTex = 2048;

        _glPixelStorei(GL_PACK_ALIGNMENT, 4);
        _glPixelStorei(GL_UNPACK_ALIGNMENT, 4);

        if (!CompileShaders(out diagnostic))
        {
            return false;
        }

        if (!Resize(Math.Max(1, width), Math.Max(1, height)))
        {
            diagnostic = "Initial FBO creation failed";
            return false;
        }

        Boolean hasDirectKms = ProbeDrmKmsDisplay();
        Boolean forceGpuReadback = String.Equals(
            Environment.GetEnvironmentVariable("LUMOS_RENDER_BACKEND"),
            "gpu-readback",
            StringComparison.OrdinalIgnoreCase);

        Double readbackMs = 0.0;
        Boolean useGpuCompositor = true;
        if (!hasDirectKms)
        {
            readbackMs = MeasureFullFrameReadbackMs(SurfaceWidth, SurfaceHeight);
            // If a render-only GPU + legacy /dev/fb0 exceeds half a 60 FPS frame budget (> 8 ms)
            // just on GPU->CPU readback (e.g. uncached Write-Combined GEM memory), keep the hardware
            // OpenGL ES GPU active while routing /dev/fb0-bound 2D layer compositing through the
            // zero-readback memory compositor so interactive UI stays locked at 60 FPS.
            if (!forceGpuReadback && readbackMs > 8.0)
            {
                useGpuCompositor = false;
                _zeroReadbackDelegate = new LumosSoftwareRenderBackend(SurfaceWidth, SurfaceHeight);
                if (_fboTex != 0U)
                {
                    UInt32 t = _fboTex;
                    _glDeleteTextures(1, &t);
                    _fboTex = 0U;
                }

                if (_fbo != 0U)
                {
                    UInt32 f = _fbo;
                    _glDeleteFramebuffers(1, &f);
                    _fbo = 0U;
                }
            }
        }

        String driverName = ReadDrmDriverName(renderNode);
        String apiShort = ParseShortApiVersion(glVersion);
        Info = new LumosRenderBackendInfo(
            Kind: LumosRenderBackendKind.OpenGlEs,
            IsHardwareAccelerated: true,
            BackendName: "OpenGL ES",
            DriverName: driverName,
            RendererName: String.IsNullOrWhiteSpace(renderer) ? driverName : renderer,
            VendorName: String.IsNullOrWhiteSpace(vendor) ? "Unknown" : vendor,
            ApiVersion: apiShort,
            DeviceNode: renderNode,
            MaxTextureSize: maxTex,
            SupportsPerspective3D: true,
            HasDirectScanout: hasDirectKms,
            MeasuredReadbackMs: readbackMs,
            UsesGpuCompositor: useGpuCompositor);

        String compMode = useGpuCompositor ? (hasDirectKms ? "gpu-kms" : "gpu-readback") : "zero-readback-fast";
        diagnostic = String.Format(
            CultureInfo.InvariantCulture,
            "EGL {0}.{1} {2} ({3} / {4} via {5}, maxTex={6}, kms={7}, readback={8:F1}ms, comp={9})",
            maj, min, apiShort, Info.RendererName, driverName, renderNode, maxTex, hasDirectKms, readbackMs, compMode);
        return true;
    }

    /// <summary>
    /// Detects whether any DRM card exposes a connected KMS display connector (direct scanout capable).
    /// Hardware-agnostic: inspects standard /sys/class/drm/card*-*/status entries.
    /// </summary>
    private static Boolean ProbeDrmKmsDisplay()
    {
        try
        {
            const String drmDir = "/sys/class/drm";
            if (!Directory.Exists(drmDir)) return false;
            foreach (String entry in Directory.GetDirectories(drmDir, "card*-*"))
            {
                String statusPath = Path.Combine(entry, "status");
                if (File.Exists(statusPath) &&
                    String.Equals(File.ReadAllText(statusPath).Trim(), "connected", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch { }

        return false;
    }

    private Double MeasureFullFrameReadbackMs(Int32 width, Int32 height)
    {
        if (width <= 0 || height <= 0 || _fbo == 0U) return 999.0;
        try
        {
            UInt32[] probeBuf = new UInt32[width * height];
            fixed (UInt32* p = probeBuf)
            {
                // Warmup draw + readback so shader/FBO init isn't counted
                BeginFrameGpu(clear: true, clearColorArgb: 0xFF102030U);
                _glReadPixels(0, 0, width, height, GL_RGBA, GL_UNSIGNED_BYTE, p);

                // Measure real steady-state full-frame GPU draw + readback latency
                Stopwatch sw = Stopwatch.StartNew();
                BeginFrameGpu(clear: true, clearColorArgb: 0xFF203040U);
                _glReadPixels(0, 0, width, height, GL_RGBA, GL_UNSIGNED_BYTE, p);
                sw.Stop();
                return sw.Elapsed.TotalMilliseconds;
            }
        }
        catch
        {
            return 999.0;
        }
    }

    private String ReadGlString(UInt32 name)
    {
        Byte* p = _glGetString(name);
        return p == null ? String.Empty : (Marshal.PtrToStringUTF8((IntPtr)p) ?? String.Empty).Trim();
    }

    private static String ParseShortApiVersion(String raw)
    {
        if (String.IsNullOrWhiteSpace(raw)) return "OpenGL ES 2.0";
        if (raw.Contains("OpenGL ES 3.2", StringComparison.OrdinalIgnoreCase)) return "OpenGL ES 3.2";
        if (raw.Contains("OpenGL ES 3.1", StringComparison.OrdinalIgnoreCase)) return "OpenGL ES 3.1";
        if (raw.Contains("OpenGL ES 3.0", StringComparison.OrdinalIgnoreCase)) return "OpenGL ES 3.0";
        if (raw.Contains("OpenGL ES 2.0", StringComparison.OrdinalIgnoreCase)) return "OpenGL ES 2.0";
        Int32 idx = raw.IndexOf("Mesa", StringComparison.OrdinalIgnoreCase);
        return idx > 0 ? raw[..idx].Trim() : raw;
    }

    private Boolean CompileShaders(out String error)
    {
        // Native top-down NDC + projective UV (vUvQ.xy / vUvQ.z) + zero-swizzle BGRA-in-RGBA channels.
        const String texVs =
            "attribute vec2 aPos;\n" +
            "attribute vec3 aUvQ;\n" +
            "varying vec3 vUvQ;\n" +
            "void main() {\n" +
            "  gl_Position = vec4(aPos, 0.0, 1.0);\n" +
            "  vUvQ = aUvQ;\n" +
            "}\n";

        const String texFs =
            "precision mediump float;\n" +
            "uniform sampler2D uTex;\n" +
            "uniform float uShade;\n" +
            "uniform vec4 uDim;\n" +
            "varying vec3 vUvQ;\n" +
            "void main() {\n" +
            "  vec2 uv = vUvQ.xy / vUvQ.z;\n" +
            "  vec3 c = texture2D(uTex, uv).rgb * uShade;\n" +
            "  c = mix(c, uDim.rgb, uDim.a);\n" +
            "  gl_FragColor = vec4(c, 1.0);\n" +
            "}\n";

        const String solidVs =
            "attribute vec2 aPos;\n" +
            "void main() {\n" +
            "  gl_Position = vec4(aPos, 0.0, 1.0);\n" +
            "}\n";

        const String solidFs =
            "precision mediump float;\n" +
            "uniform vec4 uColor;\n" +
            "void main() {\n" +
            "  gl_FragColor = uColor;\n" +
            "}\n";

        _texProg = BuildProgram(texVs, texFs, ["aPos", "aUvQ"], out error);
        if (_texProg == 0U) return false;
        _uTexSampler = GetUniform(_texProg, "uTex");
        _uTexShade = GetUniform(_texProg, "uShade");
        _uTexDim = GetUniform(_texProg, "uDim");

        _solidProg = BuildProgram(solidVs, solidFs, ["aPos"], out error);
        if (_solidProg == 0U) return false;
        _uSolidColor = GetUniform(_solidProg, "uColor");

        return true;
    }

    private UInt32 BuildProgram(String vsSrc, String fsSrc, String[] attribs, out String error)
    {
        error = String.Empty;
        UInt32 vs = CompileShader(GL_VERTEX_SHADER, vsSrc);
        if (vs == 0U) { error = "Vertex shader compile failed"; return 0U; }
        UInt32 fs = CompileShader(GL_FRAGMENT_SHADER, fsSrc);
        if (fs == 0U) { _glDeleteShader(vs); error = "Fragment shader compile failed"; return 0U; }

        UInt32 prog = _glCreateProgram();
        _glAttachShader(prog, vs);
        _glAttachShader(prog, fs);
        for (Int32 i = 0; i < attribs.Length; i++)
        {
            Byte[] aBytes = Encoding.ASCII.GetBytes(attribs[i] + "\0");
            fixed (Byte* aPtr = aBytes)
            {
                _glBindAttribLocation(prog, (UInt32)i, aPtr);
            }
        }

        _glLinkProgram(prog);
        _glDeleteShader(vs);
        _glDeleteShader(fs);

        Int32 linked = 0;
        _glGetProgramiv(prog, GL_LINK_STATUS, &linked);
        if (linked == 0)
        {
            _glDeleteProgram(prog);
            error = "Shader program link failed";
            return 0U;
        }

        return prog;
    }

    private UInt32 CompileShader(UInt32 type, String src)
    {
        UInt32 sh = _glCreateShader(type);
        Byte[] bytes = Encoding.ASCII.GetBytes(src);
        Int32 len = bytes.Length;
        fixed (Byte* p = bytes)
        {
            Byte* pp = p;
            _glShaderSource(sh, 1, &pp, &len);
        }

        _glCompileShader(sh);
        Int32 ok = 0;
        _glGetShaderiv(sh, GL_COMPILE_STATUS, &ok);
        if (ok == 0)
        {
            _glDeleteShader(sh);
            return 0U;
        }

        return sh;
    }

    private Int32 GetUniform(UInt32 prog, String name)
    {
        Byte[] bytes = Encoding.ASCII.GetBytes(name + "\0");
        fixed (Byte* p = bytes)
        {
            return _glGetUniformLocation(prog, p);
        }
    }

    private Boolean EnsureCurrent()
    {
        if (_disposed || _eglDpy == IntPtr.Zero || _eglCtx == IntPtr.Zero) return false;
        if (Environment.CurrentManagedThreadId != _ownerThreadId) return false;
        return true;
    }

    public Boolean Resize(Int32 width, Int32 height)
    {
        if (_zeroReadbackDelegate is not null)
        {
            Boolean ok = _zeroReadbackDelegate.Resize(width, height);
            SurfaceWidth = _zeroReadbackDelegate.SurfaceWidth;
            SurfaceHeight = _zeroReadbackDelegate.SurfaceHeight;
            return ok;
        }

        if (!EnsureCurrent()) return false;
        Int32 w = Math.Max(1, width);
        Int32 h = Math.Max(1, height);
        if (_fbo != 0U && _fboTex != 0U && SurfaceWidth == w && SurfaceHeight == h)
        {
            return true;
        }

        if (_fbo == 0U)
        {
            UInt32 fb = 0U;
            _glGenFramebuffers(1, &fb);
            _fbo = fb;
        }

        if (_fboTex == 0U)
        {
            UInt32 tx = 0U;
            _glGenTextures(1, &tx);
            _fboTex = tx;
        }

        _glBindTexture(GL_TEXTURE_2D, _fboTex);
        _glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, (Int32)GL_NEAREST);
        _glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, (Int32)GL_NEAREST);
        _glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, (Int32)GL_CLAMP_TO_EDGE);
        _glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, (Int32)GL_CLAMP_TO_EDGE);
        _glTexImage2D(GL_TEXTURE_2D, 0, (Int32)GL_RGBA, w, h, 0, GL_RGBA, GL_UNSIGNED_BYTE, null);

        _glBindFramebuffer(GL_FRAMEBUFFER, _fbo);
        _glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, _fboTex, 0);
        UInt32 status = _glCheckFramebufferStatus(GL_FRAMEBUFFER);
        if (status != GL_FRAMEBUFFER_COMPLETE)
        {
            return false;
        }

        SurfaceWidth = w;
        SurfaceHeight = h;
        _glViewport(0, 0, w, h);
        return true;
    }

    public void BindDirectTarget(UInt32[]? targetBuffer, Int32 width, Int32 height)
    {
        if (_zeroReadbackDelegate is not null)
        {
            _zeroReadbackDelegate.BindDirectTarget(targetBuffer, width, height);
            SurfaceWidth = _zeroReadbackDelegate.SurfaceWidth;
            SurfaceHeight = _zeroReadbackDelegate.SurfaceHeight;
        }
    }

    public ILumosRenderLayer CreateLayer(Int32 width, Int32 height)
    {
        if (_zeroReadbackDelegate is not null)
        {
            return _zeroReadbackDelegate.CreateLayer(width, height);
        }

        return new GlTextureLayer(this, width, height);
    }

    internal UInt32 AllocTexture()
    {
        if (!EnsureCurrent()) return 0U;
        UInt32 tex = 0U;
        _glGenTextures(1, &tex);
        _glBindTexture(GL_TEXTURE_2D, tex);
        _glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, (Int32)GL_NEAREST);
        _glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, (Int32)GL_NEAREST);
        _glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, (Int32)GL_CLAMP_TO_EDGE);
        _glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, (Int32)GL_CLAMP_TO_EDGE);
        return tex;
    }

    internal void DeleteTexture(UInt32 tex)
    {
        if (tex == 0U || !EnsureCurrent()) return;
        _glDeleteTextures(1, &tex);
    }

    internal void UploadTexturePixels(UInt32 tex, ReadOnlySpan<UInt32> pixels, Int32 width, Int32 height, Boolean realloc)
    {
        if (tex == 0U || width <= 0 || height <= 0 || pixels.Length < width * height || !EnsureCurrent()) return;
        _glBindTexture(GL_TEXTURE_2D, tex);
        fixed (UInt32* ptr = pixels)
        {
            if (realloc)
            {
                _glTexImage2D(GL_TEXTURE_2D, 0, (Int32)GL_RGBA, width, height, 0, GL_RGBA, GL_UNSIGNED_BYTE, ptr);
            }
            else
            {
                _glTexSubImage2D(GL_TEXTURE_2D, 0, 0, 0, width, height, GL_RGBA, GL_UNSIGNED_BYTE, ptr);
            }
        }
    }

    public void BeginFrame(Boolean clear = false, UInt32 clearColorArgb = 0xFF000000U)
    {
        if (_zeroReadbackDelegate is not null)
        {
            _zeroReadbackDelegate.BeginFrame(clear, clearColorArgb);
            return;
        }

        BeginFrameGpu(clear, clearColorArgb);
    }

    private void BeginFrameGpu(Boolean clear, UInt32 clearColorArgb)
    {
        if (!EnsureCurrent()) return;
        _glBindFramebuffer(GL_FRAMEBUFFER, _fbo);
        _glViewport(0, 0, SurfaceWidth, SurfaceHeight);
        _glDisable(GL_SCISSOR_TEST);
        _glDisable(GL_BLEND);
        if (clear)
        {
            // Native BGRA channel order inside FBO: r=B, g=G, b=R, a=1
            Single b = (clearColorArgb & 0xFFU) / 255.0f;
            Single g = ((clearColorArgb >> 8) & 0xFFU) / 255.0f;
            Single r = ((clearColorArgb >> 16) & 0xFFU) / 255.0f;
            _glClearColor(b, g, r, 1.0f);
            _glClear(GL_COLOR_BUFFER_BIT);
        }
    }

    public void SetClipRect(Int32 x, Int32 y, Int32 width, Int32 height)
    {
        if (_zeroReadbackDelegate is not null)
        {
            _zeroReadbackDelegate.SetClipRect(x, y, width, height);
            return;
        }

        if (!EnsureCurrent()) return;
        Int32 x0 = Math.Clamp(x, 0, SurfaceWidth);
        Int32 y0 = Math.Clamp(y, 0, SurfaceHeight);
        Int32 x1 = Math.Clamp(x + Math.Max(0, width), x0, SurfaceWidth);
        Int32 y1 = Math.Clamp(y + Math.Max(0, height), y0, SurfaceHeight);
        _glEnable(GL_SCISSOR_TEST);
        // Top-down NDC layout aligns FBO y=0 directly with top row of display -> no Y inversion needed!
        _glScissor(x0, y0, x1 - x0, y1 - y0);
    }

    public void ResetClipRect()
    {
        if (_zeroReadbackDelegate is not null)
        {
            _zeroReadbackDelegate.ResetClipRect();
            return;
        }

        if (!EnsureCurrent()) return;
        _glDisable(GL_SCISSOR_TEST);
    }

    private Single ToNdcX(Single px) => ((2.0f * px) / SurfaceWidth) - 1.0f;
    private Single ToNdcY(Single py) => ((2.0f * py) / SurfaceHeight) - 1.0f;

    public void DrawSolidRect(Int32 x, Int32 y, Int32 width, Int32 height, UInt32 argbColor)
    {
        if (_zeroReadbackDelegate is not null)
        {
            _zeroReadbackDelegate.DrawSolidRect(x, y, width, height, argbColor);
            return;
        }

        if (!EnsureCurrent() || width <= 0 || height <= 0) return;
        UInt32 aByte = (argbColor >> 24) & 0xFFU;
        if (aByte == 0U) return;

        Single b = (argbColor & 0xFFU) / 255.0f;
        Single g = ((argbColor >> 8) & 0xFFU) / 255.0f;
        Single r = ((argbColor >> 16) & 0xFFU) / 255.0f;
        Single a = aByte / 255.0f;

        if (aByte < 255U)
        {
            _glEnable(GL_BLEND);
            _glBlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
        }
        else
        {
            _glDisable(GL_BLEND);
        }

        Single x0 = ToNdcX(x);
        Single y0 = ToNdcY(y);
        Single x1 = ToNdcX(x + width);
        Single y1 = ToNdcY(y + height);

        Single* verts = stackalloc Single[8]
        {
            x0, y0,
            x1, y0,
            x0, y1,
            x1, y1
        };

        _glUseProgram(_solidProg);
        _glUniform4f(_uSolidColor, b, g, r, a);
        _glEnableVertexAttribArray(0);
        _glDisableVertexAttribArray(1);
        _glVertexAttribPointer(0, 2, GL_FLOAT, 0, 0, verts);
        _glDrawArrays(GL_TRIANGLE_STRIP, 0, 4);

        if (aByte < 255U)
        {
            _glDisable(GL_BLEND);
        }
    }

    public void DrawRectOutline(Int32 x, Int32 y, Int32 width, Int32 height, Int32 thickness, UInt32 argbColor)
    {
        if (_zeroReadbackDelegate is not null)
        {
            _zeroReadbackDelegate.DrawRectOutline(x, y, width, height, thickness, argbColor);
            return;
        }

        Int32 t = Math.Max(1, thickness);
        if (width <= 0 || height <= 0) return;
        DrawSolidRect(x, y, width, t, argbColor);
        DrawSolidRect(x, y + height - t, width, t, argbColor);
        DrawSolidRect(x, y + t, t, Math.Max(0, height - (t * 2)), argbColor);
        DrawSolidRect(x + width - t, y + t, t, Math.Max(0, height - (t * 2)), argbColor);
    }

    public void DrawLayerQuad(
        ILumosRenderLayer layer,
        Int32 srcX, Int32 srcY, Int32 srcW, Int32 srcH,
        Int32 dstX, Int32 dstY, Int32 dstW, Int32 dstH,
        Single shade = 1.0f,
        Byte dimAlpha = 0,
        UInt32 dimColorRgb = 0x080A10U,
        Boolean bilinear = false)
    {
        if (_zeroReadbackDelegate is not null)
        {
            _zeroReadbackDelegate.DrawLayerQuad(layer, srcX, srcY, srcW, srcH, dstX, dstY, dstW, dstH, shade, dimAlpha, dimColorRgb, bilinear);
            return;
        }

        if (!EnsureCurrent() || layer is not GlTextureLayer glLayer || glLayer.TextureId == 0U ||
            glLayer.Width <= 0 || glLayer.Height <= 0 || srcW <= 0 || srcH <= 0 || dstW <= 0 || dstH <= 0)
        {
            return;
        }

        Single u0 = (Single)srcX / glLayer.Width;
        Single v0 = (Single)srcY / glLayer.Height;
        Single u1 = (Single)(srcX + srcW) / glLayer.Width;
        Single v1 = (Single)(srcY + srcH) / glLayer.Height;

        Single x0 = ToNdcX(dstX);
        Single y0 = ToNdcY(dstY);
        Single x1 = ToNdcX(dstX + dstW);
        Single y1 = ToNdcY(dstY + dstH);

        Single* pos = stackalloc Single[8]
        {
            x0, y0,
            x1, y0,
            x0, y1,
            x1, y1
        };
        Single* uvq = stackalloc Single[12]
        {
            u0, v0, 1.0f,
            u1, v0, 1.0f,
            u0, v1, 1.0f,
            u1, v1, 1.0f
        };

        DrawTexturedStrip(glLayer, pos, uvq, shade, dimAlpha, dimColorRgb, bilinear);
    }

    public void DrawLayerPerspectiveQuad(
        ILumosRenderLayer layer,
        Int32 srcX, Int32 srcY, Int32 srcW, Int32 srcH,
        Int32 dstX, Int32 dstY, Int32 dstW, Int32 dstH,
        Int32 yTiltPx,
        Single shade = 1.0f)
    {
        if (_zeroReadbackDelegate is not null)
        {
            _zeroReadbackDelegate.DrawLayerPerspectiveQuad(layer, srcX, srcY, srcW, srcH, dstX, dstY, dstW, dstH, yTiltPx, shade);
            return;
        }

        if (!EnsureCurrent() || layer is not GlTextureLayer glLayer || glLayer.TextureId == 0U ||
            glLayer.Width <= 0 || glLayer.Height <= 0 || srcW <= 0 || srcH <= 0 || dstW <= 1 || dstH <= 1)
        {
            return;
        }

        Single u0 = (Single)srcX / glLayer.Width;
        Single v0 = (Single)srcY / glLayer.Height;
        Single u1 = (Single)(srcX + srcW) / glLayer.Width;
        Single v1 = (Single)(srcY + srcH) / glLayer.Height;

        Single x0 = ToNdcX(dstX);
        Single x1 = ToNdcX(dstX + dstW);
        Single yTopL = ToNdcY(dstY);
        Single yBotL = ToNdcY(dstY + dstH);
        Single yTopR = ToNdcY(dstY + yTiltPx);
        Single yBotR = ToNdcY(dstY + dstH - yTiltPx);

        // True projective q-weighting eliminates trapezoid diagonal seam artifacts across the 2 triangles!
        Single rightH = MathF.Max(2.0f, dstH - (2.0f * yTiltPx));
        Single qL = 1.0f;
        Single qR = Math.Clamp(rightH / dstH, 0.2f, 2.5f);

        Single* pos = stackalloc Single[8]
        {
            x0, yTopL,
            x1, yTopR,
            x0, yBotL,
            x1, yBotR
        };
        Single* uvq = stackalloc Single[12]
        {
            u0 * qL, v0 * qL, qL,
            u1 * qR, v0 * qR, qR,
            u0 * qL, v1 * qL, qL,
            u1 * qR, v1 * qR, qR
        };

        DrawTexturedStrip(glLayer, pos, uvq, shade, 0, 0U, bilinear: true);
    }

    private void DrawTexturedStrip(
        GlTextureLayer glLayer,
        Single* pos,
        Single* uvq,
        Single shade,
        Byte dimAlpha,
        UInt32 dimColorRgb,
        Boolean bilinear)
    {
        _glDisable(GL_BLEND);
        _glUseProgram(_texProg);
        _glActiveTexture(GL_TEXTURE0);
        _glBindTexture(GL_TEXTURE_2D, glLayer.TextureId);

        Int32 filter = bilinear ? (Int32)GL_LINEAR : (Int32)GL_NEAREST;
        if (glLayer.LastFilter != filter)
        {
            _glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, filter);
            _glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, filter);
            glLayer.LastFilter = filter;
        }

        Single dimB = (dimColorRgb & 0xFFU) / 255.0f;
        Single dimG = ((dimColorRgb >> 8) & 0xFFU) / 255.0f;
        Single dimR = ((dimColorRgb >> 16) & 0xFFU) / 255.0f;
        Single dimA = dimAlpha / 255.0f;

        _glUniform1i(_uTexSampler, 0);
        _glUniform1f(_uTexShade, Math.Clamp(shade, 0.0f, 1.0f));
        _glUniform4f(_uTexDim, dimB, dimG, dimR, dimA);

        _glEnableVertexAttribArray(0);
        _glEnableVertexAttribArray(1);
        _glVertexAttribPointer(0, 2, GL_FLOAT, 0, 0, pos);
        _glVertexAttribPointer(1, 3, GL_FLOAT, 0, 0, uvq);
        _glDrawArrays(GL_TRIANGLE_STRIP, 0, 4);
    }

    public Boolean EndFrameToBuffer(
        Span<UInt32> dstArgb,
        Int32 dstWidth,
        Int32 dstHeight,
        Int32 dirtyX = 0,
        Int32 dirtyY = 0,
        Int32 dirtyW = -1,
        Int32 dirtyH = -1)
    {
        if (_zeroReadbackDelegate is not null)
        {
            return _zeroReadbackDelegate.EndFrameToBuffer(dstArgb, dstWidth, dstHeight, dirtyX, dirtyY, dirtyW, dirtyH);
        }

        if (!EnsureCurrent() || dstWidth != SurfaceWidth || dstHeight != SurfaceHeight || dstArgb.Length < SurfaceWidth * SurfaceHeight)
        {
            return false;
        }

        Int32 rx = Math.Clamp(dirtyX, 0, SurfaceWidth);
        Int32 ry = Math.Clamp(dirtyY, 0, SurfaceHeight);
        Int32 rw = dirtyW < 0 ? (SurfaceWidth - rx) : Math.Min(dirtyW, SurfaceWidth - rx);
        Int32 rh = dirtyH < 0 ? (SurfaceHeight - ry) : Math.Min(dirtyH, SurfaceHeight - ry);
        if (rw <= 0 || rh <= 0)
        {
            return true;
        }

        _glBindFramebuffer(GL_FRAMEBUFFER, _fbo);
        _glDisable(GL_SCISSOR_TEST);

        fixed (UInt32* dstBase = dstArgb)
        {
            if (rx == 0 && rw == SurfaceWidth)
            {
                // Single contiguous GPU readback directly into destination RAM backbuffer (zero swizzle, zero flip!)
                _glReadPixels(0, ry, SurfaceWidth, rh, GL_RGBA, GL_UNSIGNED_BYTE, dstBase + ((Int64)ry * SurfaceWidth));
            }
            else
            {
                Int32 need = rw * rh;
                if (_readbackRowScratch.Length < need)
                {
                    _readbackRowScratch = new UInt32[need];
                }

                fixed (UInt32* scratchPtr = _readbackRowScratch)
                {
                    _glReadPixels(rx, ry, rw, rh, GL_RGBA, GL_UNSIGNED_BYTE, scratchPtr);
                    Int64 rowBytes = (Int64)rw * 4L;
                    for (Int32 r = 0; r < rh; r++)
                    {
                        Buffer.MemoryCopy(
                            scratchPtr + ((Int64)r * rw),
                            dstBase + (((Int64)(ry + r) * SurfaceWidth) + rx),
                            rowBytes,
                            rowBytes);
                    }
                }
            }
        }

        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _zeroReadbackDelegate?.Dispose();
        _zeroReadbackDelegate = null;

        try
        {
            if (_eglDpy != IntPtr.Zero)
            {
                if (_eglCtx != IntPtr.Zero && Environment.CurrentManagedThreadId == _ownerThreadId)
                {
                    if (_texProg != 0U) { _glDeleteProgram(_texProg); _texProg = 0U; }
                    if (_solidProg != 0U) { _glDeleteProgram(_solidProg); _solidProg = 0U; }
                    if (_fboTex != 0U) { UInt32 t = _fboTex; _glDeleteTextures(1, &t); _fboTex = 0U; }
                    if (_fbo != 0U) { UInt32 f = _fbo; _glDeleteFramebuffers(1, &f); _fbo = 0U; }
                }

                _ = _eglMakeCurrent(_eglDpy, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                if (_eglSurface != IntPtr.Zero) { _ = _eglDestroySurface(_eglDpy, _eglSurface); _eglSurface = IntPtr.Zero; }
                if (_eglCtx != IntPtr.Zero) { _ = _eglDestroyContext(_eglDpy, _eglCtx); _eglCtx = IntPtr.Zero; }
                _ = _eglTerminate(_eglDpy);
                _eglDpy = IntPtr.Zero;
            }
        }
        catch { }

        if (_gbmDev != IntPtr.Zero && _gbmDeviceDestroy != null)
        {
            try { _gbmDeviceDestroy(_gbmDev); } catch { }
            _gbmDev = IntPtr.Zero;
        }

        if (_drmFd >= 0)
        {
            _ = NativeLinuxInterop.Close(_drmFd);
            _drmFd = -1;
        }

        if (_libGles != IntPtr.Zero) { NativeLibrary.Free(_libGles); _libGles = IntPtr.Zero; }
        if (_libEgl != IntPtr.Zero) { NativeLibrary.Free(_libEgl); _libEgl = IntPtr.Zero; }
        if (_libGbm != IntPtr.Zero) { NativeLibrary.Free(_libGbm); _libGbm = IntPtr.Zero; }
    }

    private sealed class GlTextureLayer : ILumosRenderLayer
    {
        private readonly LumosEglGlesRenderBackend _owner;
        private UInt32[] _subRectScratch = [];

        public UInt32 TextureId { get; private set; }
        public Int32 Width { get; private set; }
        public Int32 Height { get; private set; }
        public Int32 LastFilter { get; set; } = (Int32)GL_NEAREST;
        public Boolean IsHardwareTexture => TextureId != 0U;

        public GlTextureLayer(LumosEglGlesRenderBackend owner, Int32 width, Int32 height)
        {
            _owner = owner;
            TextureId = owner.AllocTexture();
            Width = 0;
            Height = 0;
            if (width > 0 && height > 0)
            {
                // Texture storage will be allocated on first UploadPixels/UploadSubRect.
            }
        }

        public void UploadPixels(ReadOnlySpan<UInt32> pixels, Int32 width, Int32 height)
        {
            if (TextureId == 0U || width <= 0 || height <= 0 || pixels.Length < width * height) return;
            Boolean realloc = Width != width || Height != height;
            Width = width;
            Height = height;
            _owner.UploadTexturePixels(TextureId, pixels, width, height, realloc);
        }

        public void UploadSubRect(ReadOnlySpan<UInt32> fullBuffer, Int32 fullWidth, Int32 fullHeight, Int32 sx, Int32 sy, Int32 sw, Int32 sh)
        {
            if (TextureId == 0U || fullWidth <= 0 || fullHeight <= 0 || fullBuffer.Length < fullWidth * fullHeight || sw <= 0 || sh <= 0)
            {
                return;
            }

            Int32 x0 = Math.Clamp(sx, 0, fullWidth);
            Int32 y0 = Math.Clamp(sy, 0, fullHeight);
            Int32 cw = Math.Min(sw, fullWidth - x0);
            Int32 ch = Math.Min(sh, fullHeight - y0);
            if (cw <= 0 || ch <= 0) return;

            Int32 need = cw * ch;
            if (_subRectScratch.Length < need)
            {
                _subRectScratch = new UInt32[need];
            }

            Int64 rowBytes = (Int64)cw * 4L;
            fixed (UInt32* srcPtr = fullBuffer)
            fixed (UInt32* dstPtr = _subRectScratch)
            {
                for (Int32 r = 0; r < ch; r++)
                {
                    Buffer.MemoryCopy(
                        srcPtr + (((Int64)(y0 + r) * fullWidth) + x0),
                        dstPtr + ((Int64)r * cw),
                        rowBytes,
                        rowBytes);
                }
            }

            UploadPixels(_subRectScratch.AsSpan(0, need), cw, ch);
        }

        public void Dispose()
        {
            if (TextureId != 0U)
            {
                _owner.DeleteTexture(TextureId);
                TextureId = 0U;
            }

            _subRectScratch = [];
            Width = 0;
            Height = 0;
        }
    }
}
