using System.Runtime.InteropServices;

namespace SharePrototype;

internal sealed partial class ObsGpuEngine
{
    // Only called by the explicit regression-check mode. The regular preview
    // and sharing paths never stage textures or copy captured pixels to the CPU.
    internal double CheckFrameSignal()
    {
        if (!started || disposed) return 0;
        IntPtr stage = IntPtr.Zero;
        bool mapped = false;
        obs_enter_graphics();
        try
        {
            IntPtr texture = obs_get_main_texture();
            if (texture == IntPtr.Zero) return 0;
            uint textureWidth = gs_texture_get_width(texture), textureHeight = gs_texture_get_height(texture);
            int format = gs_texture_get_color_format(texture);
            if (format is not (3 or 4 or 5)) throw new InvalidOperationException($"Unsupported regression-check texture format: {format}");
            stage = gs_stagesurface_create(textureWidth, textureHeight, format);
            if (stage == IntPtr.Zero) throw new InvalidOperationException("Could not inspect the rendered frame.");
            gs_stage_texture(stage, texture);
            if (!gs_stagesurface_map(stage, out var pixels, out uint stride)) return 0;
            mapped = true;
            int samples = 0, nonBlack = 0;
            for (uint y = 1; y < textureHeight; y += Math.Max(1u, textureHeight / 32))
                for (uint x = 1; x < textureWidth; x += Math.Max(1u, textureWidth / 64))
                {
                    uint pixel = (uint)Marshal.ReadInt32(pixels, checked((int)(y * stride + x * 4)));
                    if ((pixel & 255) > 16 || ((pixel >> 8) & 255) > 16 || ((pixel >> 16) & 255) > 16) nonBlack++;
                    samples++;
                }
            return samples == 0 ? 0 : nonBlack / (double)samples;
        }
        finally
        {
            if (mapped) gs_stagesurface_unmap(stage);
            if (stage != IntPtr.Zero) gs_stagesurface_destroy(stage);
            obs_leave_graphics();
        }
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_enter_graphics();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void obs_leave_graphics();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr obs_get_main_texture();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern uint gs_texture_get_width(IntPtr texture);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern uint gs_texture_get_height(IntPtr texture);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern int gs_texture_get_color_format(IntPtr texture);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern IntPtr gs_stagesurface_create(uint width, uint height, int format);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void gs_stagesurface_destroy(IntPtr stage);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void gs_stage_texture(IntPtr stage, IntPtr texture);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] [return: MarshalAs(UnmanagedType.I1)] static extern bool gs_stagesurface_map(IntPtr stage, out IntPtr pixels, out uint stride);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] static extern void gs_stagesurface_unmap(IntPtr stage);
}
