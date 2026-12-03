using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using OpenTaskbar.Interop;
using Windows.UI;
using Windows.UI.Composition;
using Windows.UI.Composition.Desktop;

namespace OpenTaskbar.Glass
{
    /// <summary>
    /// A click-through, never-activating top-level window that renders real-time
    /// "liquid glass" shapes with the DWM host backdrop (live blur of whatever is behind),
    /// anti-aliased rounded clipping, a specular border, gloss and a soft shadow.
    /// The WPF content window sits on top of it (owned), so this layer only paints the material.
    /// </summary>
    internal sealed class GlassSurface : IDisposable
    {
        private const string ClassName = "OpenTaskbar.GlassSurface";
        private static Native.WndProc _wndProc;   // must stay rooted
        private static bool _registered;

        private readonly DesktopWindowTarget _target;
        private readonly ContainerVisual _root;
        private readonly List<GlassShape> _shapes = new();
        public IntPtr Handle { get; }

        public GlassSurface()
        {
            EnsureClass();
            int ex = Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST |
                     Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_NOREDIRECTIONBITMAP;
            Handle = Native.CreateWindowEx(ex, ClassName, "OpenTaskbar Glass", Native.WS_POPUP, 0, 0, 1, 1,
                                           IntPtr.Zero, IntPtr.Zero, Native.GetModuleHandle(IntPtr.Zero), IntPtr.Zero);
            if (Handle == IntPtr.Zero) throw new InvalidOperationException("CreateWindowEx failed " + Marshal.GetLastWin32Error());
            Native.SetLayeredWindowAttributes(Handle, 0, 255, Native.LWA_ALPHA);
            int on = 1;
            Native.DwmSetWindowAttribute(Handle, Native.DWMWA_USE_HOSTBACKDROPBRUSH, ref on, 4);
            int noCorners = 1; // DWMWCP_DONOTROUND
            Native.DwmSetWindowAttribute(Handle, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref noCorners, 4);

            _target = CompositionHost.CreateTarget(Handle, false);
            _root = CompositionHost.Compositor.CreateContainerVisual();
            _root.RelativeSizeAdjustment = Vector2.One;
            _target.Root = _root;
        }

        private static void EnsureClass()
        {
            if (_registered) return;
            _wndProc = (h, m, w, l) => m == Native.WM_MOUSEACTIVATE ? new IntPtr(Native.MA_NOACTIVATE) : Native.DefWindowProc(h, m, w, l);
            var wc = new Native.WNDCLASSEX
            {
                cbSize = Marshal.SizeOf<Native.WNDCLASSEX>(),
                lpfnWndProc = _wndProc,
                hInstance = Native.GetModuleHandle(IntPtr.Zero),
                lpszClassName = ClassName
            };
            Native.RegisterClassEx(ref wc);
            _registered = true;
        }

        public GlassShape AddShape()
        {
            var s = new GlassShape(CompositionHost.Compositor);
            _shapes.Add(s);
            _root.Children.InsertAtTop(s.Root);
            return s;
        }

        /// <summary>Places the surface (physical pixels) directly beneath the given content window.</summary>
        public void SetBounds(int x, int y, int w, int h, IntPtr insertBelow)
        {
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, x, y, w, h, Native.SWP_NOACTIVATE);
            if (insertBelow != IntPtr.Zero)
                Native.SetWindowPos(Handle, insertBelow, 0, 0, 0, 0, Native.SWP_NOACTIVATE | Native.SWP_NOMOVE | Native.SWP_NOSIZE);
        }

        public void Show() => Native.ShowWindow(Handle, Native.SW_SHOWNA);
        public void Hide() => Native.ShowWindow(Handle, Native.SW_HIDE);

        public void Dispose()
        {
            try { _target.Root = null; _target.Dispose(); } catch { }
            Native.DestroyWindow(Handle);
        }

        /// <summary>Material from user settings; the tint follows the wallpaper when adaptive tint is on.</summary>
        public static GlassMaterial MaterialFrom(Core.GlassSettings g, double shadowRadius, bool followTheme = true)
        {
            var tint = Core.Motion.ParseColor(g.Tint, System.Windows.Media.Color.FromRgb(28, 28, 30));
            if (Core.AppSettings.Current.AdaptiveTint && Core.WallpaperTint.Current is System.Windows.Media.Color w) tint = w;
            double opacity = Core.AppSettings.Current.AdaptiveTint ? Math.Max(g.TintOpacity, 0.38) : g.TintOpacity;
            if (followTheme && Core.Appearance.Light)
            {
                // light "frosted" glass, like the macOS light menu bar / dock
                var baseLight = System.Windows.Media.Color.FromRgb(0xF6, 0xF6, 0xF8);
                tint = Core.AppSettings.Current.AdaptiveTint ? Core.Theme.Lerp(tint, baseLight, 0.85) : baseLight;
                opacity = Math.Clamp(opacity + 0.32, 0.5, 0.85);
            }
            Core.TimeTheme.Apply(ref tint, ref opacity, followTheme && Core.Appearance.Light);
            return new GlassMaterial
            {
                Blur = g.Blur,
                Tint = tint,
                TintOpacity = opacity,
                Gloss = g.Gloss,
                Border = g.Border,
                Shadow = g.Shadow,
                ShadowRadius = shadowRadius
            };
        }

        public static bool TransparencyEnabled
        {
            get
            {
                try
                {
                    using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                    return k?.GetValue("EnableTransparency") is not int v || v != 0;
                }
                catch { return true; }
            }
        }
    }

    /// <summary>One rounded glass "pill / panel". All values are physical pixels.</summary>
    internal sealed class GlassShape
    {
        private readonly Compositor _c;
        public ContainerVisual Root { get; }
        private readonly ContainerVisual _body;
        private readonly SpriteVisual _blur, _tint, _gloss;
        private readonly SpriteVisual _shadowSprite;
        private readonly CompositionVisualSurface _shadowSurface;
        private readonly DropShadow _shadow;
        private readonly ShapeVisual _shadowShapeVisual, _borderVisual;
        private readonly CompositionRoundedRectangleGeometry _clipGeo, _shadowGeo, _borderGeo;
        private readonly CompositionColorBrush _tintBrush;
        private readonly CompositionLinearGradientBrush _glossBrush, _borderBrush;
        private readonly CompositionColorGradientStop _glossTop, _glossMid, _borderTop, _borderBottom;
        private readonly CompositionSpriteShape _borderShape;

        public GlassShape(Compositor c)
        {
            _c = c;
            Root = c.CreateContainerVisual();

            // --- soft shadow: the rounded shape is rendered into a visual surface and used as the
            // shadow's alpha mask, so the shadow follows the exact pill outline (a LayerVisual shadow
            // is always rectangular). The sprite is padded so the blur is never clipped.
            _shadow = c.CreateDropShadow();
            _shadow.BlurRadius = 28; _shadow.Offset = new Vector3(0, 8, 0); _shadow.Color = Color.FromArgb(255, 0, 0, 0); _shadow.Opacity = 0.35f;
            _shadowShapeVisual = c.CreateShapeVisual();
            _shadowGeo = c.CreateRoundedRectangleGeometry();
            var shadowFill = c.CreateSpriteShape(_shadowGeo);
            shadowFill.FillBrush = c.CreateColorBrush(Color.FromArgb(255, 0, 0, 0));
            _shadowShapeVisual.Shapes.Add(shadowFill);
            _shadowSurface = c.CreateVisualSurface();
            _shadowSurface.SourceVisual = _shadowShapeVisual;
            var mask = c.CreateSurfaceBrush(_shadowSurface);
            mask.Stretch = CompositionStretch.None;
            mask.HorizontalAlignmentRatio = 0; mask.VerticalAlignmentRatio = 0;
            _shadow.Mask = mask;
            _shadowSprite = c.CreateSpriteVisual();
            _shadowSprite.Brush = mask;          // the black fill itself sits fully under the opaque glass
            _shadowSprite.Shadow = _shadow;
            Root.Children.InsertAtTop(_shadowSprite);

            // --- glass body: live backdrop blur + tint + gloss, clipped to the rounded shape
            _body = c.CreateContainerVisual();
            _body.RelativeSizeAdjustment = Vector2.One;
            _clipGeo = c.CreateRoundedRectangleGeometry();
            _body.Clip = c.CreateGeometricClip(_clipGeo);

            _blur = c.CreateSpriteVisual();
            _blur.RelativeSizeAdjustment = Vector2.One;
            _blur.Brush = c.CreateHostBackdropBrush();
            _body.Children.InsertAtTop(_blur);

            _tint = c.CreateSpriteVisual();
            _tint.RelativeSizeAdjustment = Vector2.One;
            _tintBrush = c.CreateColorBrush(Color.FromArgb(90, 30, 30, 32));
            _tint.Brush = _tintBrush;
            _body.Children.InsertAtTop(_tint);

            _gloss = c.CreateSpriteVisual();
            _gloss.RelativeSizeAdjustment = Vector2.One;
            _glossBrush = c.CreateLinearGradientBrush();
            _glossBrush.StartPoint = new Vector2(0, 0); _glossBrush.EndPoint = new Vector2(0, 1);
            _glossTop = c.CreateColorGradientStop(0f, Color.FromArgb(40, 255, 255, 255));
            _glossMid = c.CreateColorGradientStop(0.55f, Color.FromArgb(0, 255, 255, 255));
            _glossBrush.ColorStops.Add(_glossTop); _glossBrush.ColorStops.Add(_glossMid);
            _gloss.Brush = _glossBrush;
            _body.Children.InsertAtTop(_gloss);
            Root.Children.InsertAtTop(_body);

            // --- specular hairline border (brighter on top, like light catching the edge)
            _borderVisual = c.CreateShapeVisual();
            _borderVisual.RelativeSizeAdjustment = Vector2.One;
            _borderGeo = c.CreateRoundedRectangleGeometry();
            _borderShape = c.CreateSpriteShape(_borderGeo);
            _borderBrush = c.CreateLinearGradientBrush();
            _borderBrush.StartPoint = new Vector2(0, 0); _borderBrush.EndPoint = new Vector2(0, 1);
            _borderTop = c.CreateColorGradientStop(0f, Color.FromArgb(110, 255, 255, 255));
            _borderBottom = c.CreateColorGradientStop(1f, Color.FromArgb(30, 255, 255, 255));
            _borderBrush.ColorStops.Add(_borderTop); _borderBrush.ColorStops.Add(_borderBottom);
            _borderShape.StrokeBrush = _borderBrush;
            _borderShape.StrokeThickness = 1f;
            _borderVisual.Shapes.Add(_borderShape);
            Root.Children.InsertAtTop(_borderVisual);
        }

        private Vector4 _lastRect = new(float.NaN);
        private float _lastRadius = float.NaN;

        public void SetRect(float x, float y, float w, float h, float radius)
        {
            w = Math.Max(1, w); h = Math.Max(1, h);
            radius = Math.Clamp(radius, 0, Math.Min(w, h) / 2f);
            // unchanged geometry → skip (avoids re-rendering the shadow mask every frame)
            var key = new Vector4(MathF.Round(x, 1), MathF.Round(y, 1), MathF.Round(w, 1), MathF.Round(h, 1));
            float rr = MathF.Round(radius, 1);
            if (key == _lastRect && rr == _lastRadius) return;
            _lastRect = key; _lastRadius = rr;
            Root.Offset = new Vector3(x, y, 0);
            Root.Size = new Vector2(w, h);
            var size = new Vector2(w, h);
            var r = new Vector2(radius, radius);
            _clipGeo.Size = size; _clipGeo.CornerRadius = r;
            _shadowGeo.Size = size; _shadowGeo.CornerRadius = r;
            float pad = _shadow.BlurRadius * 2 + Math.Abs(_shadow.Offset.Y) + 4;
            var padded = new Vector2(w + pad * 2, h + pad * 2);
            _shadowSprite.Offset = new Vector3(-pad, -pad, 0);
            _shadowSprite.Size = padded;
            _shadowShapeVisual.Size = padded;
            _shadowSurface.SourceSize = padded;
            _shadowGeo.Offset = new Vector2(pad, pad);
            _borderGeo.Offset = new Vector2(0.5f, 0.5f);
            _borderGeo.Size = new Vector2(w - 1, h - 1);
            _borderGeo.CornerRadius = new Vector2(Math.Max(0, radius - 0.5f), Math.Max(0, radius - 0.5f));
        }

        public float Opacity { get => Root.Opacity; set { if (Root.Opacity != value) Root.Opacity = value; } }
        public bool Visible { get => Root.IsVisible; set => Root.IsVisible = value; }

        /// <summary>Applies the material recipe.</summary>
        public void SetMaterial(GlassMaterial m)
        {
            _lastRect = new Vector4(float.NaN);   // shadow size may change: re-apply geometry next frame
            bool blur = m.Blur && GlassSurface.TransparencyEnabled;
            _blur.IsVisible = blur;
            byte tintA = (byte)Math.Clamp(blur ? m.TintOpacity * 255 : Math.Max(0.92, m.TintOpacity) * 255, 0, 255);
            _tintBrush.Color = Color.FromArgb(tintA, m.Tint.R, m.Tint.G, m.Tint.B);
            _glossTop.Color = Color.FromArgb((byte)(m.Gloss * 255), 255, 255, 255);
            _borderTop.Color = Color.FromArgb((byte)(m.Border * 255), 255, 255, 255);
            _borderBottom.Color = Color.FromArgb((byte)(m.Border * 0.3 * 255), 255, 255, 255);
            _borderVisual.IsVisible = m.Border > 0.001;
            _shadow.Opacity = (float)m.Shadow;
            _shadow.BlurRadius = (float)m.ShadowRadius;
            _shadow.Offset = new Vector3(0, (float)(m.ShadowRadius * 0.28), 0);
            _shadowSprite.IsVisible = m.Shadow > 0.001;
        }
    }

    internal struct GlassMaterial
    {
        public bool Blur;
        public System.Windows.Media.Color Tint;
        public double TintOpacity, Gloss, Border, Shadow, ShadowRadius;
    }
}
