using System;
using System.Runtime.InteropServices;
using OpenTaskbar.Interop;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;
using WinRT;

namespace OpenTaskbar.Glass
{
    /// <summary>Owns the single Windows.UI.Composition compositor bound to the WPF UI thread.</summary>
    internal static class CompositionHost
    {
        private static IntPtr _dispatcherQueueController;
        private static Compositor _compositor;

        public static Compositor Compositor
        {
            get
            {
                if (_compositor == null)
                {
                    if (Windows.System.DispatcherQueue.GetForCurrentThread() == null)
                    {
                        var opts = new Native.DispatcherQueueOptions
                        {
                            dwSize = Marshal.SizeOf<Native.DispatcherQueueOptions>(),
                            threadType = 2,     // DQTYPE_THREAD_CURRENT
                            apartmentType = 0   // DQTAT_COM_NONE (WPF already initialised STA)
                        };
                        Marshal.ThrowExceptionForHR(Native.CreateDispatcherQueueController(opts, out _dispatcherQueueController));
                    }
                    _compositor = new Compositor();
                }
                return _compositor;
            }
        }

        public static unsafe DesktopWindowTarget CreateTarget(IntPtr hwnd, bool topmost)
        {
            IntPtr unknown = ((IWinRTObject)Compositor).NativeObject.ThisPtr;
            Guid iid = new Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"); // ICompositorDesktopInterop
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, ref iid, out IntPtr interop));
            try
            {
                var vtable = *(IntPtr**)interop;
                var create = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, IntPtr*, int>)vtable[3];
                IntPtr result;
                Marshal.ThrowExceptionForHR(create(interop, hwnd, topmost ? 1 : 0, &result));
                return DesktopWindowTarget.FromAbi(result);
            }
            finally { Marshal.Release(interop); }
        }
    }
}
