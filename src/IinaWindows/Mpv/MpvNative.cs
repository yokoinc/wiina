using System;
using System.Runtime.InteropServices;

namespace IinaWindows.Mpv
{
    /// <summary>
    /// P/Invoke bindings for the libmpv client API (libmpv-2.dll), including the
    /// software render API used to draw video into a WPF bitmap.
    /// Reference: https://github.com/mpv-player/mpv/blob/master/include/mpv/client.h
    ///            https://github.com/mpv-player/mpv/blob/master/include/mpv/render.h
    /// </summary>
    internal static class MpvNative
    {
        public const string Library = "libmpv-2.dll";

        // mpv_format
        public const int FormatString = 1;
        public const int FormatFlag = 3;
        public const int FormatInt64 = 4;
        public const int FormatDouble = 5;

        // mpv_event_id
        public const int EventShutdown = 1;
        public const int EventEndFile = 7;
        public const int EventFileLoaded = 8;
        public const int EventPropertyChange = 22;
        public const int EventHook = 25;

        // mpv_end_file_reason et mpv_error
        public const int EndFileError = 4;
        public const int ErrorLoadingFailed = -13;
        public const int ErrorAudioOutput = -14;
        public const int ErrorNothingToPlay = -16;
        public const int ErrorUnknownFormat = -17;

        // mpv_render_param_type
        public const int RenderParamApiType = 1;
        public const int RenderParamNextFrameInfo = 11;
        public const int RenderParamSkipRendering = 13;
        public const int RenderParamSwSize = 17;
        public const int RenderParamSwFormat = 18;
        public const int RenderParamSwStride = 19;
        public const int RenderParamSwPointer = 20;

        // mpv_render_update_flag
        public const ulong RenderUpdateFrame = 1;

        // mpv_render_frame_info_flag
        public const ulong FrameInfoRedraw = 2;
        public const ulong FrameInfoRepeat = 4;

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr mpv_create();

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_initialize(IntPtr ctx);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern void mpv_terminate_destroy(IntPtr ctx);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern void mpv_wakeup(IntPtr ctx);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_set_option_string(
            IntPtr ctx,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_set_property_string(
            IntPtr ctx,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string data);

        /// <summary>Executes a command line exactly as written in input.conf (e.g. "seek 5").</summary>
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_command_string(
            IntPtr ctx,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string args);

        /// <summary>Executes a command given as a NULL-terminated array of UTF-8 strings.</summary>
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_command(IntPtr ctx, IntPtr[] args);

        /// <summary>Renvoie une chaîne UTF-8 allouée par mpv, à libérer avec mpv_free (ou zéro).</summary>
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr mpv_get_property_string(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string name);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern void mpv_free(IntPtr data);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_observe_property(
            IntPtr ctx,
            ulong replyUserdata,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
            int format);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_hook_add(
            IntPtr ctx,
            ulong replyUserdata,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string name,
            int priority);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_hook_continue(IntPtr ctx, ulong id);

        /// <summary>Returns a pointer to an event owned by libmpv; valid until the next call.</summary>
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr mpv_wait_event(IntPtr ctx, double timeout);

        // ---- Render API ----

        [StructLayout(LayoutKind.Sequential)]
        public struct RenderParam
        {
            public int Type;
            public IntPtr Data;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct RenderFrameInfo
        {
            public ulong Flags;
            public long TargetTime;
        }

        public delegate void RenderUpdateCallback(IntPtr userdata);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_render_context_create(out IntPtr renderCtx, IntPtr ctx, [In] RenderParam[] parameters);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern void mpv_render_context_set_update_callback(IntPtr renderCtx, RenderUpdateCallback callback, IntPtr userdata);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern ulong mpv_render_context_update(IntPtr renderCtx);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_render_context_render(IntPtr renderCtx, [In] RenderParam[] parameters);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern int mpv_render_context_get_info(IntPtr renderCtx, RenderParam param);

        /// <summary>Signale à mpv qu'une image a été montrée : c'est ainsi qu'il se cale sur l'écran.</summary>
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern void mpv_render_context_report_swap(IntPtr renderCtx);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern void mpv_render_context_free(IntPtr renderCtx);

        [StructLayout(LayoutKind.Sequential)]
        public struct MpvEvent
        {
            public int EventId;
            public int Error;
            public ulong ReplyUserdata;
            public IntPtr Data;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MpvEventProperty
        {
            public IntPtr Name;   // const char*
            public int Format;    // mpv_format
            public IntPtr Data;   // pointer to the value (double*, int*, char**, ...)
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MpvEventHook
        {
            public IntPtr Name;
            public ulong Id;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MpvEventEndFile
        {
            public int Reason;
            public int Error;            // valable si Reason vaut EndFileError
            public long PlaylistEntryId;
        }
    }
}
