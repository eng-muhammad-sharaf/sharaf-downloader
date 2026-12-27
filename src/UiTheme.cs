using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Media;
using System.Windows.Shapes;

namespace SharafDownloader
{

    // Text drawn as hollow DOUBLE outline (his SH/SHARAF reference,
    // 2026-12-25): the widened glyph stroke is split into an outer
    // gold line and an inner gold line by SUBTRACTING the middle
    // channel geometry, so the channel and the letter interior carry
    // NO colour at all — whatever is underneath shows through
    // («مجوف من الداخل مفيش فيه اي لون اللي يظهر يكون اللي تحته»),
    // while the edges themselves are thick heavy gold
    // («حواف الخط تكون تقيله ودهبي»).
    public class OutlineTextBlock : FrameworkElement
    {
        public string Text
        {
            get { return _text; }
            set
            {
                _text = value ?? "";
                // SH-style lettering is capitals; Arabic is unaffected
                // by ToUpperInvariant, and Arabic updates set Arabic
                // before Text changes again.
                if (!Arabic)
                {
                    _text = _text.ToUpperInvariant();
                    // Generous letter spacing like his exact-match
                    // reference (2026-12-25): thin space between
                    // letters, word spaces stay wider.
                    System.Text.StringBuilder sb = new System.Text.StringBuilder();
                    for (int i = 0; i < _text.Length; i++)
                    {
                        if (_text[i] == ' ') { sb.Append("\u2009 \u2009"); continue; }
                        if (i > 0 && _text[i - 1] != ' ') sb.Append('\u2009');
                        sb.Append(_text[i]);
                    }
                    _text = sb.ToString();
                }
                _geoCache = null; _drawCache = null;
                InvalidateMeasure(); InvalidateVisual();
            }
        }
        private string _text = "";
        private Geometry _geoCache;
        private Geometry _drawCache;
        public FontFamily FontFamily { get; set; }
        public double FontSize { get; set; }
        public FontWeight FontWeight { get; set; }
        public Brush Stroke { get; set; }
        public double StrokeThickness { get; set; }
        // Kept for call-site compatibility; the hollow channel is now
        // subtracted geometrically, never painted, so this brush is
        // not used for colour any more.
        public Brush GapBrush { get; set; }
        public double GapThickness { get; set; }
        public bool Arabic { get; set; }

        private FormattedText MakeFormattedText()
        {
            Typeface tf = new Typeface(FontFamily, FontStyles.Normal, FontWeight, FontStretches.Normal);
            return new FormattedText(
                _text,
                System.Globalization.CultureInfo.GetCultureInfo(Arabic ? "ar-EG" : "en-US"),
                Arabic ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                tf, FontSize, Brushes.Black, 1.0);
        }

        // Glyph geometry tightened to its real bounds: Arabic shaping
        // otherwise leaves a wide empty band beside the words (his
        // «كل التنزيلات بعيدة اوي» screenshot), pushing the heading
        // away from the Eye of Horus.
        private Geometry MakeGeometry()
        {
            if (_geoCache != null) return _geoCache;
            FormattedText ft = MakeFormattedText();
            Geometry geo = ft.BuildGeometry(new Point(0, 0));
            Rect b = geo.Bounds;
            if (b.IsEmpty) return geo;
            Geometry tight = geo.Clone();
            tight.Transform = new TranslateTransform(6 - b.X, 6 - b.Y);
            tight.Freeze();
            _geoCache = tight;
            return tight;
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            Rect b = MakeGeometry().Bounds;
            // Padding for the double-outline stroke width.
            return new Size(b.Width + 6, b.Height + 6);
        }

        protected override void OnRender(DrawingContext dc)
        {
            Geometry geo = MakeGeometry();
            // Arabic: round joins/caps — miter+square made spiky,
            // jagged edges on Arabic curves («شكل الكلمه وحش»,
            // 2026-12-25). English SH lettering keeps miter/square.
            Pen pen = new Pen(Stroke, StrokeThickness)
            {
                LineJoin = Arabic ? PenLineJoin.Round : PenLineJoin.Miter,
                StartLineCap = Arabic ? PenLineCap.Round : PenLineCap.Square,
                EndLineCap = Arabic ? PenLineCap.Round : PenLineCap.Square
            };
            pen.Freeze();
            // Widened stroke region, minus the middle channel region:
            // two thick gold edge bands, truly transparent between
            // them and inside the letters.
            if (_drawCache != null) { dc.DrawGeometry(Stroke, null, _drawCache); return; }
            Geometry band = geo.GetWidenedPathGeometry(pen, 0.25, ToleranceType.Absolute);
            if (GapThickness > 0 && GapThickness < StrokeThickness)
            {
                Pen gap = new Pen(Brushes.Black, GapThickness)
                {
                    LineJoin = Arabic ? PenLineJoin.Round : PenLineJoin.Miter,
                    StartLineCap = Arabic ? PenLineCap.Round : PenLineCap.Square,
                    EndLineCap = Arabic ? PenLineCap.Round : PenLineCap.Square
                };
                gap.Freeze();
                Geometry channel = geo.GetWidenedPathGeometry(gap, 0.25, ToleranceType.Absolute);
                band = new CombinedGeometry(GeometryCombineMode.Exclude, band, channel);
            }
            band.Freeze();
            _drawCache = band;
            dc.DrawGeometry(Stroke, null, band);
        }
    }

    public static class UiTheme
    {
        public static bool IsDarkMode { get; private set; }

        // Performance caches (2026-12-25 lag fix): theme/language switches
        // used to re-decode every artwork image, re-parse the Fluent XAML
        // (~120ms) and recreate brushes on every rebuild.
        private static readonly System.Collections.Generic.Dictionary<string, System.Windows.Media.Imaging.BitmapImage> _imageCache =
            new System.Collections.Generic.Dictionary<string, System.Windows.Media.Imaging.BitmapImage>();
        private static readonly System.Collections.Generic.Dictionary<string, SolidColorBrush> _brushCache =
            new System.Collections.Generic.Dictionary<string, SolidColorBrush>();
        private static readonly System.Collections.Generic.Dictionary<string, Brush> _bgCache =
            new System.Collections.Generic.Dictionary<string, Brush>();
        private static readonly System.Collections.Generic.Dictionary<bool, ResourceDictionary> _fluentCache =
            new System.Collections.Generic.Dictionary<bool, ResourceDictionary>();

        public static System.Windows.Media.Imaging.BitmapImage LoadCachedImage(string path)
        {
            System.Windows.Media.Imaging.BitmapImage img;
            if (_imageCache.TryGetValue(path, out img)) return img;
            img = new System.Windows.Media.Imaging.BitmapImage();
            img.BeginInit();
            img.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            img.UriSource = new Uri(path);
            img.EndInit();
            img.Freeze();
            _imageCache[path] = img;
            return img;
        }

        public static SolidColorBrush BgApp;
        public static SolidColorBrush BgSurface;
        public static SolidColorBrush BgSidebar;
        public static SolidColorBrush BgSubtle;
        public static SolidColorBrush BorderLight;
        public static SolidColorBrush BorderFocus;

        public static SolidColorBrush Primary;
        public static SolidColorBrush PrimaryHover;
        public static SolidColorBrush PrimarySoft;
        public static SolidColorBrush PrimaryText;

        public static SolidColorBrush TextMain;
        public static SolidColorBrush TextMuted;
        public static SolidColorBrush TextSubtle;

        public static SolidColorBrush Green;
        public static SolidColorBrush GreenSoft;
        public static SolidColorBrush Amber;
        public static SolidColorBrush AmberSoft;
        public static SolidColorBrush Red;
        public static SolidColorBrush RedSoft;
        public static SolidColorBrush Blue;
        public static SolidColorBrush BlueSoft;
        public static SolidColorBrush Purple;
        public static SolidColorBrush PurpleSoft;
        public static SolidColorBrush SlateSoft;

        public static readonly FontFamily MainFont = new FontFamily("Segoe UI, Tahoma, Arial");

        // SH/SHARAF wordmark (his reference image, 2026-12-25): large
        // serif/collegiate capitals with a double gold outline and
        // hollow interior. Georgia/Times ship with Windows; fallbacks
        // keep the same feel on other PCs. Arabic uses an elegant
        // display face with the same double-outline treatment.
        public static readonly FontFamily ScriptFont =
            new FontFamily("Times New Roman, Book Antiqua, Palatino Linotype, Georgia, Segoe UI");
        // Clean elegant naskh for Arabic headings. Andalus (the old
        // first choice) is a jagged decorative face and looked ugly/
        // unreadable hollow-outlined in his photo 2026-12-25
        // («شكل الكلمه كدا وحش») — Traditional Arabic first now.
        public static readonly FontFamily ArabicDisplayFont =
            new FontFamily("Traditional Arabic, Sakkal Majalla, Simplified Arabic, Segoe UI");

        // Heavy/rich gold («دهبي تقيل»): deep gold gradient with a
        // bright shine band, readable on navy (dark) and cream (light).
        public static Brush HeavyGoldBrush()
        {
            LinearGradientBrush g = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1)
            };
            if (IsDarkMode)
            {
                // Refined antique gold like his exact-match image:
                // even, crisp, no glow/shine band.
                g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#E6C87A"), 0.0));
                g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#C9A24B"), 0.55));
                g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#A87F2D"), 1.0));
            }
            else
            {
                g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#B8860B"), 0.0));
                g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#966F08"), 0.55));
                g.GradientStops.Add(new GradientStop((Color)ColorConverter.ConvertFromString("#7A5200"), 1.0));
            }
            g.Freeze();
            return g;
        }

        public static OutlineTextBlock CreateWordmark(string text, double fontSize, bool arabic, Brush gapBrush)
        {
            // Hollow double-outline lettering (his SH/SHARAF image):
            // outer + inner heavy-gold lines, open hollow channel and
            // interior, both showing the background.
            return new OutlineTextBlock
            {
                Arabic = arabic,
                Text = text,
                FontFamily = arabic ? ArabicDisplayFont : ScriptFont,
                FontSize = fontSize,
                // Arabic regular weight: bold Arabic stems are so
                // thick the outline fills them solid, killing the
                // hollow interior he asked for.
                FontWeight = arabic ? FontWeights.Normal : FontWeights.Medium,
                Stroke = HeavyGoldBrush(),
                // Exact-match reference (2026-12-25): English CLEAN
                // thin double gold lines, each ≈1.05px, narrow hollow
                // channel, refined not chunky.
                // Arabic: same DOUBLE gold outline as English (his
                // SH instruction), but round-joined on a clean naskh
                // face — the jagged mess in his 2026-12-25 photo was
                // Andalus + miter joins, not the double outline. A
                // single outline filled thin Arabic stems solid and
                // killed the hollow interior; the subtracted channel
                // keeps interior + channel fully transparent.
                StrokeThickness = arabic ? 5.6 : 3.4,
                GapBrush = gapBrush,
                GapThickness = arabic ? 2.6 : 1.3,
                // Geometry is pre-shaped; keep element LTR so RTL parents
                // do not mirror the lettering.
                FlowDirection = FlowDirection.LeftToRight,
                VerticalAlignment = VerticalAlignment.Center
            };
        }

        static UiTheme()
        {
            ApplyTheme(false);
        }

        public static void ApplyTheme(bool darkMode)
        {
            IsDarkMode = darkMode;
            if (darkMode)
            {
                BgApp = FreezeBrush("#081426");
                BgSurface = FreezeBrush("#0E2140");
                BgSidebar = FreezeBrush("#0A1A33");
                BgSubtle = FreezeBrush("#16305A");
                BorderLight = FreezeBrush("#8A6D2F");
                BorderFocus = FreezeBrush("#E3C565");

                Primary = FreezeBrush("#C9A227");
                PrimaryHover = FreezeBrush("#E3C565");
                PrimarySoft = FreezeBrush("#2A2410");
                PrimaryText = FreezeBrush("#FFFFFF");

                TextMain = FreezeBrush("#F7F0DC");
                TextMuted = FreezeBrush("#CBBF9E");
                TextSubtle = FreezeBrush("#9C8F6E");

                Green = FreezeBrush("#4ADE80");
                GreenSoft = FreezeBrush("#143326");
                Amber = FreezeBrush("#FBBF24");
                AmberSoft = FreezeBrush("#3B280D");
                Red = FreezeBrush("#F87171");
                RedSoft = FreezeBrush("#3C181C");
                Blue = FreezeBrush("#60A5FA");
                BlueSoft = FreezeBrush("#172554");
                Purple = FreezeBrush("#C084FC");
                PurpleSoft = FreezeBrush("#2E1A47");
                SlateSoft = FreezeBrush("#8A6D2F");
            }
            else
            {
                BgApp = FreezeBrush("#F7F0DC");
                BgSurface = FreezeBrush("#FFF9E8");
                BgSidebar = FreezeBrush("#F1E6C8");
                BgSubtle = FreezeBrush("#EDE0BC");
                BorderLight = FreezeBrush("#D8C48F");
                BorderFocus = FreezeBrush("#A8841C");

                Primary = FreezeBrush("#A8841C");
                PrimaryHover = FreezeBrush("#C9A227");
                PrimarySoft = FreezeBrush("#F3E7C3");
                PrimaryText = FreezeBrush("#FFF9E8");

                TextMain = FreezeBrush("#14263F");
                TextMuted = FreezeBrush("#6E6248");
                TextSubtle = FreezeBrush("#9C8F6E");

                Green = FreezeBrush("#15803D");
                GreenSoft = FreezeBrush("#DCFCE7");
                Amber = FreezeBrush("#B45309");
                AmberSoft = FreezeBrush("#FEF3C7");
                Red = FreezeBrush("#B91C1C");
                RedSoft = FreezeBrush("#FEE2E2");
                Blue = FreezeBrush("#1D4ED8");
                BlueSoft = FreezeBrush("#DBEAFE");
                Purple = FreezeBrush("#6D28D9");
                PurpleSoft = FreezeBrush("#EDE9FE");
                SlateSoft = FreezeBrush("#D8C48F");
            }
        }

        // His background artwork (2026-12-25): ALL shapes (arch, sun disc,
        // script S, staircase, lotus/papyrus, temple, corner geometry,
        // frame) in gold line-art, recomposed per theme: navy in Dark,
        // cream/papyrus in Light. assets/bg-dark.jpg / bg-light.jpg.
        public static Brush AppBackgroundBrush()
        {
            try
            {
                string path = global::System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                    "assets", IsDarkMode ? "bg-dark.jpg" : "bg-light.jpg");
                Brush cachedBg;
                if (_bgCache.TryGetValue(path, out cachedBg)) return cachedBg;
                if (System.IO.File.Exists(path))
                {
                    ImageBrush brush = new ImageBrush(LoadCachedImage(path))
                    {
                        Stretch = Stretch.UniformToFill,
                        AlignmentX = AlignmentX.Center,
                        AlignmentY = AlignmentY.Center
                    };
                    brush.Freeze();
                    _bgCache[path] = brush;
                    return brush;
                }
            }
            catch { }
            return BgApp;
        }

        // Same colour, given alpha: lets the background artwork show
        // through panels/cards while keeping text readable.
        public static SolidColorBrush Translucent(SolidColorBrush b, byte alpha)
        {
            Color c = b.Color;
            string key = "T" + alpha + c.ToString();
            SolidColorBrush t;
            if (_brushCache.TryGetValue(key, out t)) return t;
            t = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
            t.Freeze();
            _brushCache[key] = t;
            return t;
        }

        private static SolidColorBrush FreezeBrush(string hex)
        {
            SolidColorBrush b;
            if (_brushCache.TryGetValue(hex, out b)) return b;
            Color c = (Color)ColorConverter.ConvertFromString(hex);
            b = new SolidColorBrush(c);
            b.Freeze();
            _brushCache[hex] = b;
            return b;
        }

        // Windows 11 Fluent finish, in the app's own navy/gold (dark) and
        // papyrus/gold (light) identity: slim rounded scrollbars, rounded
        // menus/dropdowns with soft shadow and hover/selected states,
        // pill tabs, Fluent checkboxes/inputs. Installed as implicit
        // styles on the Application so every window, popup, context menu
        // and tooltip picks them up; re-installed on every theme rebuild.
        public static Brush InputBrush()
        {
            return FreezeBrush(IsDarkMode ? "#10264A" : "#FFFDF4");
        }

        public static Brush InputBorderBrush()
        {
            return FreezeBrush(IsDarkMode ? "#59E3C565" : "#59A8841C");
        }

        private static string Hex(SolidColorBrush b)
        {
            return b.Color.ToString();
        }

        private static bool _fluentInstalled;

        public static void InstallFluentStyles()
        {
            try
            {
                if (Application.Current == null) return;
                // Colours live in DynamicResource brushes: a theme switch
                // only updates 12 brushes instead of swapping the whole
                // style dictionary (which re-styled every element, ~85ms).
                ResourceDictionary res = Application.Current.Resources;
                res["SharafSurface"] = BgSurface;
                res["SharafSubtle"] = BgSubtle;
                res["SharafBorder"] = BorderLight;
                res["SharafAccent"] = Primary;
                res["SharafAccentHover"] = PrimaryHover;
                res["SharafText"] = TextMain;
                res["SharafMuted"] = TextMuted;
                res["SharafSelected"] = PrimarySoft;
                res["SharafInput"] = InputBrush();
                res["SharafHover"] = FreezeBrush(IsDarkMode ? "#24E3C565" : "#1AA8841C");
                res["SharafMenuBorder"] = FreezeBrush(IsDarkMode ? "#40E3C565" : "#33A8841C");
                res["SharafThumb"] = FreezeBrush(IsDarkMode ? "#7A6A45" : "#B7A678");
                res["SharafOnAccent"] = FreezeBrush(IsDarkMode ? "#14263F" : "#FFFFFF");
                if (_fluentInstalled) return;
                string xaml = FluentXaml
                    .Replace("__SURFACE__", "{DynamicResource SharafSurface}")
                    .Replace("__SUBTLE__", "{DynamicResource SharafSubtle}")
                    .Replace("__BORDER__", "{DynamicResource SharafBorder}")
                    .Replace("__ACCENTHOVER__", "{DynamicResource SharafAccentHover}")
                    .Replace("__ACCENT__", "{DynamicResource SharafAccent}")
                    .Replace("__TEXT__", "{DynamicResource SharafText}")
                    .Replace("__MUTED__", "{DynamicResource SharafMuted}")
                    .Replace("__SELECTED__", "{DynamicResource SharafSelected}")
                    .Replace("__INPUT__", "{DynamicResource SharafInput}")
                    .Replace("__HOVER__", "{DynamicResource SharafHover}")
                    .Replace("__MENUBORDER__", "{DynamicResource SharafMenuBorder}")
                    .Replace("__THUMB__", "{DynamicResource SharafThumb}")
                    .Replace("__ONACCENT__", "{DynamicResource SharafOnAccent}");
                ResourceDictionary dict = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(xaml);
                dict["__SharafFluent"] = true;
                Application.Current.Resources.MergedDictionaries.Add(dict);
                _fluentInstalled = true;
            }
            catch { }
        }

        // Idle prewarm: parse the other theme's Fluent dictionary and
        // decode both themes' artwork so the first toggle is instant too.
        public static void PrewarmOtherTheme()
        {
            try
            {
                string dir = global::System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets");
                string[] files = new string[] {
                    "horus-head-dark.png","horus-head-light.png","eye-of-horus-dark.png","eye-of-horus-light.png",
                    "horus-falcon-dark.png","horus-falcon-light.png","strip-left-dark.png","strip-left-light.png",
                    "strip-right-dark.png","strip-right-light.png","strip-center-dark.png","strip-center-light.png",
                    "wings-dark.png","wings-light.png","icon-256.png","icon-light-512.png","logo-mark-white.png",
                    "bg-dark.jpg","bg-light.jpg" };
                for (int i = 0; i < files.Length; i++)
                {
                    string fp = global::System.IO.Path.Combine(dir, files[i]);
                    if (System.IO.File.Exists(fp)) LoadCachedImage(fp);
                }
            }
            catch { }
        }

        private const string FluentXaml = @"
<ResourceDictionary xmlns=""http://schemas.microsoft.com/winfx/2006/xaml/presentation""
                    xmlns:x=""http://schemas.microsoft.com/winfx/2006/xaml""
                    xmlns:p=""clr-namespace:System.Windows.Controls.Primitives;assembly=PresentationFramework"">

  <!-- ===== ScrollBar: slim, rounded thumb, no arrows (Win11) ===== -->
  <Style x:Key=""FluentRepeatButton"" TargetType=""{x:Type RepeatButton}"">
    <Setter Property=""Focusable"" Value=""False""/>
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""{x:Type RepeatButton}"">
          <Border Background=""Transparent""/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key=""FluentThumb"" TargetType=""{x:Type Thumb}"">
    <Setter Property=""Focusable"" Value=""False""/>
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""{x:Type Thumb}"">
          <Border x:Name=""thumb"" Background=""__THUMB__"" CornerRadius=""4"" Margin=""4,2""/>
          <ControlTemplate.Triggers>
            <Trigger Property=""IsMouseOver"" Value=""True"">
              <Setter TargetName=""thumb"" Property=""Background"" Value=""__ACCENTHOVER__""/>
              <Setter TargetName=""thumb"" Property=""Margin"" Value=""2,2""/>
            </Trigger>
            <Trigger Property=""IsDragging"" Value=""True"">
              <Setter TargetName=""thumb"" Property=""Background"" Value=""__ACCENT__""/>
              <Setter TargetName=""thumb"" Property=""Margin"" Value=""2,2""/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key=""FluentThumbH"" TargetType=""{x:Type Thumb}"">
    <Setter Property=""Focusable"" Value=""False""/>
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""{x:Type Thumb}"">
          <Border x:Name=""thumb"" Background=""__THUMB__"" CornerRadius=""4"" Margin=""2,4""/>
          <ControlTemplate.Triggers>
            <Trigger Property=""IsMouseOver"" Value=""True"">
              <Setter TargetName=""thumb"" Property=""Background"" Value=""__ACCENTHOVER__""/>
              <Setter TargetName=""thumb"" Property=""Margin"" Value=""2,2""/>
            </Trigger>
            <Trigger Property=""IsDragging"" Value=""True"">
              <Setter TargetName=""thumb"" Property=""Background"" Value=""__ACCENT__""/>
              <Setter TargetName=""thumb"" Property=""Margin"" Value=""2,2""/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
    <ControlTemplate x:Key=""FluentScrollBarVertical"" TargetType=""{x:Type ScrollBar}"">
    <Grid Background=""Transparent"">
      <Track x:Name=""PART_Track"" IsDirectionReversed=""True"">
        <Track.DecreaseRepeatButton>
          <RepeatButton Style=""{StaticResource FluentRepeatButton}"" Command=""ScrollBar.PageUpCommand""/>
        </Track.DecreaseRepeatButton>
        <Track.Thumb>
          <Thumb Style=""{StaticResource FluentThumb}"" MinHeight=""28""/>
        </Track.Thumb>
        <Track.IncreaseRepeatButton>
          <RepeatButton Style=""{StaticResource FluentRepeatButton}"" Command=""ScrollBar.PageDownCommand""/>
        </Track.IncreaseRepeatButton>
      </Track>
    </Grid>
  </ControlTemplate>
  <ControlTemplate x:Key=""FluentScrollBarHorizontal"" TargetType=""{x:Type ScrollBar}"">
    <Grid Background=""Transparent"">
      <Track x:Name=""PART_Track"">
        <Track.DecreaseRepeatButton>
          <RepeatButton Style=""{StaticResource FluentRepeatButton}"" Command=""ScrollBar.PageLeftCommand""/>
        </Track.DecreaseRepeatButton>
        <Track.Thumb>
          <Thumb Style=""{StaticResource FluentThumbH}"" MinWidth=""28""/>
        </Track.Thumb>
        <Track.IncreaseRepeatButton>
          <RepeatButton Style=""{StaticResource FluentRepeatButton}"" Command=""ScrollBar.PageRightCommand""/>
        </Track.IncreaseRepeatButton>
      </Track>
    </Grid>
  </ControlTemplate>
  <Style TargetType=""{x:Type ScrollBar}"">
    <Setter Property=""Width"" Value=""12""/>
    <Setter Property=""MinWidth"" Value=""12""/>
    <Setter Property=""Background"" Value=""Transparent""/>
    <Setter Property=""Template"" Value=""{StaticResource FluentScrollBarVertical}""/>
    <Style.Triggers>
      <Trigger Property=""Orientation"" Value=""Horizontal"">
        <Setter Property=""Width"" Value=""Auto""/>
        <Setter Property=""MinWidth"" Value=""0""/>
        <Setter Property=""Height"" Value=""12""/>
        <Setter Property=""MinHeight"" Value=""12""/>
        <Setter Property=""Template"" Value=""{StaticResource FluentScrollBarHorizontal}""/>
      </Trigger>
    </Style.Triggers>
  </Style>

  <!-- ===== ScrollViewer ===== -->
  <Style TargetType=""{x:Type ScrollViewer}"">
    <Setter Property=""Background"" Value=""Transparent""/>
    <Setter Property=""BorderThickness"" Value=""0""/>
    <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""{x:Type ScrollViewer}"">
          <Grid Background=""{TemplateBinding Background}"">
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width=""*""/>
              <ColumnDefinition Width=""Auto""/>
            </Grid.ColumnDefinitions>
            <Grid.RowDefinitions>
              <RowDefinition Height=""*""/>
              <RowDefinition Height=""Auto""/>
            </Grid.RowDefinitions>
            <ScrollContentPresenter Grid.Row=""0"" Grid.Column=""0""
              CanContentScroll=""{TemplateBinding CanContentScroll}""
              Margin=""{TemplateBinding Padding}""/>
            <ScrollBar x:Name=""PART_VerticalScrollBar"" Grid.Row=""0"" Grid.Column=""1""
              Value=""{Binding VerticalOffset, Mode=OneWay, RelativeSource={RelativeSource TemplatedParent}}""
              Maximum=""{Binding ScrollableHeight, Mode=OneWay, RelativeSource={RelativeSource TemplatedParent}}""
              ViewportSize=""{Binding ViewportHeight, Mode=OneWay, RelativeSource={RelativeSource TemplatedParent}}""
              Visibility=""{Binding ComputedVerticalScrollBarVisibility, Mode=OneWay, RelativeSource={RelativeSource TemplatedParent}}""
              Cursor=""Arrow""/>
            <ScrollBar x:Name=""PART_HorizontalScrollBar"" Grid.Row=""1"" Grid.Column=""0"" Orientation=""Horizontal""
              Value=""{Binding HorizontalOffset, Mode=OneWay, RelativeSource={RelativeSource TemplatedParent}}""
              Maximum=""{Binding ScrollableWidth, Mode=OneWay, RelativeSource={RelativeSource TemplatedParent}}""
              ViewportSize=""{Binding ViewportWidth, Mode=OneWay, RelativeSource={RelativeSource TemplatedParent}}""
              Visibility=""{Binding ComputedHorizontalScrollBarVisibility, Mode=OneWay, RelativeSource={RelativeSource TemplatedParent}}""
              Cursor=""Arrow""/>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- ===== CheckBox ===== -->
  <Style TargetType=""{x:Type CheckBox}"">
    <Setter Property=""Foreground"" Value=""__TEXT__""/>
    <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""{x:Type CheckBox}"">
          <Grid Background=""Transparent"">
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width=""Auto""/>
              <ColumnDefinition Width=""*""/>
            </Grid.ColumnDefinitions>
            <Border x:Name=""box"" Width=""20"" Height=""20"" CornerRadius=""5""
                    Background=""__INPUT__"" BorderBrush=""__MUTED__"" BorderThickness=""1""
                    VerticalAlignment=""Center"">
              <Path x:Name=""check"" Data=""M1,5 L4.5,8.5 L11,1"" Width=""12"" Height=""10""
                    Stretch=""Fill"" Stroke=""__ONACCENT__"" StrokeThickness=""2""
                    StrokeStartLineCap=""Round"" StrokeEndLineCap=""Round"" StrokeLineJoin=""Round""
                    HorizontalAlignment=""Center"" VerticalAlignment=""Center"" Visibility=""Collapsed""/>
            </Border>
            <ContentPresenter Grid.Column=""1"" Margin=""9,0,0,0"" VerticalAlignment=""Center""
                              RecognizesAccessKey=""True""/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property=""IsMouseOver"" Value=""True"">
              <Setter TargetName=""box"" Property=""BorderBrush"" Value=""__ACCENT__""/>
            </Trigger>
            <Trigger Property=""IsChecked"" Value=""True"">
              <Setter TargetName=""box"" Property=""Background"" Value=""__ACCENT__""/>
              <Setter TargetName=""box"" Property=""BorderBrush"" Value=""__ACCENT__""/>
              <Setter TargetName=""check"" Property=""Visibility"" Value=""Visible""/>
            </Trigger>
            <Trigger Property=""IsEnabled"" Value=""False"">
              <Setter Property=""Opacity"" Value=""0.45""/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- ===== RadioButton ===== -->
  <Style TargetType=""{x:Type RadioButton}"">
    <Setter Property=""Foreground"" Value=""__TEXT__""/>
    <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""{x:Type RadioButton}"">
          <Grid Background=""Transparent"">
            <Grid.ColumnDefinitions>
              <ColumnDefinition Width=""Auto""/>
              <ColumnDefinition Width=""*""/>
            </Grid.ColumnDefinitions>
            <Border x:Name=""ring"" Width=""20"" Height=""20"" CornerRadius=""10""
                    Background=""__INPUT__"" BorderBrush=""__MUTED__"" BorderThickness=""1""
                    VerticalAlignment=""Center"">
              <Border x:Name=""dot"" Width=""10"" Height=""10"" CornerRadius=""5""
                      Background=""__ACCENT__"" HorizontalAlignment=""Center""
                      VerticalAlignment=""Center"" Visibility=""Collapsed""/>
            </Border>
            <ContentPresenter Grid.Column=""1"" Margin=""9,0,0,0"" VerticalAlignment=""Center""
                              RecognizesAccessKey=""True""/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property=""IsMouseOver"" Value=""True"">
              <Setter TargetName=""ring"" Property=""BorderBrush"" Value=""__ACCENT__""/>
            </Trigger>
            <Trigger Property=""IsChecked"" Value=""True"">
              <Setter TargetName=""ring"" Property=""BorderBrush"" Value=""__ACCENT__""/>
              <Setter TargetName=""dot"" Property=""Visibility"" Value=""Visible""/>
            </Trigger>
            <Trigger Property=""IsEnabled"" Value=""False"">
              <Setter Property=""Opacity"" Value=""0.45""/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- ===== TextBox / PasswordBox: rounded, accent focus underline ===== -->
  <Style TargetType=""{x:Type TextBox}"">
    <Setter Property=""Foreground"" Value=""__TEXT__""/>
    <Setter Property=""CaretBrush"" Value=""__TEXT__""/>
    <Setter Property=""SelectionBrush"" Value=""__ACCENT__""/>
    <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""{x:Type TextBox}"">
          <Grid>
            <Border x:Name=""bd"" Background=""{TemplateBinding Background}""
                    BorderBrush=""{TemplateBinding BorderBrush}""
                    BorderThickness=""{TemplateBinding BorderThickness}"" CornerRadius=""6""/>
            <ScrollViewer x:Name=""PART_ContentHost"" Margin=""{TemplateBinding Padding}""
                          Focusable=""False""
                          HorizontalScrollBarVisibility=""Hidden""
                          VerticalScrollBarVisibility=""Hidden""/>
            <Border x:Name=""underline"" Height=""2"" CornerRadius=""1"" Background=""__ACCENT__""
                    VerticalAlignment=""Bottom"" Margin=""8,0,8,0"" Visibility=""Collapsed""/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property=""IsMouseOver"" Value=""True"">
              <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""__ACCENT__""/>
            </Trigger>
            <Trigger Property=""IsKeyboardFocusWithin"" Value=""True"">
              <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""__ACCENT__""/>
              <Setter TargetName=""underline"" Property=""Visibility"" Value=""Visible""/>
            </Trigger>
            <Trigger Property=""IsEnabled"" Value=""False"">
              <Setter Property=""Opacity"" Value=""0.5""/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType=""{x:Type PasswordBox}"">
    <Setter Property=""Foreground"" Value=""__TEXT__""/>
    <Setter Property=""CaretBrush"" Value=""__TEXT__""/>
    <Setter Property=""SelectionBrush"" Value=""__ACCENT__""/>
    <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""{x:Type PasswordBox}"">
          <Grid>
            <Border x:Name=""bd"" Background=""{TemplateBinding Background}""
                    BorderBrush=""{TemplateBinding BorderBrush}""
                    BorderThickness=""{TemplateBinding BorderThickness}"" CornerRadius=""6""/>
            <ScrollViewer x:Name=""PART_ContentHost"" Margin=""{TemplateBinding Padding}""
                          Focusable=""False""
                          HorizontalScrollBarVisibility=""Hidden""
                          VerticalScrollBarVisibility=""Hidden""/>
            <Border x:Name=""underline"" Height=""2"" CornerRadius=""1"" Background=""__ACCENT__""
                    VerticalAlignment=""Bottom"" Margin=""8,0,8,0"" Visibility=""Collapsed""/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property=""IsMouseOver"" Value=""True"">
              <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""__ACCENT__""/>
            </Trigger>
            <Trigger Property=""IsKeyboardFocusWithin"" Value=""True"">
              <Setter TargetName=""bd"" Property=""BorderBrush"" Value=""__ACCENT__""/>
              <Setter TargetName=""underline"" Property=""Visibility"" Value=""Visible""/>
            </Trigger>
            <Trigger Property=""IsEnabled"" Value=""False"">
              <Setter Property=""Opacity"" Value=""0.5""/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- ===== ComboBoxItem: Win11 picker rows ===== -->
  <Style TargetType=""{x:Type ComboBoxItem}"">
    <Setter Property=""Background"" Value=""Transparent""/>
    <Setter Property=""Foreground"" Value=""__TEXT__""/>
    <Setter Property=""Padding"" Value=""10,7""/>
    <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""{x:Type ComboBoxItem}"">
          <Border x:Name=""bd"" Background=""{TemplateBinding Background}"" CornerRadius=""5"" Margin=""2,1"">
            <Grid>
              <Grid.ColumnDefinitions>
                <ColumnDefinition Width=""Auto""/>
                <ColumnDefinition Width=""*""/>
              </Grid.ColumnDefinitions>
              <Border x:Name=""bar"" Width=""3"" CornerRadius=""2"" Background=""__ACCENT__""
                      Height=""16"" VerticalAlignment=""Center"" Margin=""3,0,0,0"" Visibility=""Collapsed""/>
              <ContentPresenter Grid.Column=""1"" Margin=""7,0,4,0""
                                VerticalAlignment=""Center""
                                Content=""{TemplateBinding Content}""
                                ContentTemplate=""{TemplateBinding ContentTemplate}""/>
            </Grid>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property=""IsHighlighted"" Value=""True"">
              <Setter TargetName=""bd"" Property=""Background"" Value=""__HOVER__""/>
            </Trigger>
            <Trigger Property=""IsSelected"" Value=""True"">
              <Setter TargetName=""bd"" Property=""Background"" Value=""__SELECTED__""/>
              <Setter TargetName=""bar"" Property=""Visibility"" Value=""Visible""/>
              <Setter Property=""FontWeight"" Value=""SemiBold""/>
            </Trigger>
            <Trigger Property=""IsEnabled"" Value=""False"">
              <Setter Property=""Opacity"" Value=""0.45""/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- ===== ContextMenu / MenuItem ===== -->
  <Style TargetType=""{x:Type ContextMenu}"">
    <Setter Property=""Background"" Value=""__SURFACE__""/>
    <Setter Property=""Foreground"" Value=""__TEXT__""/>
    <Setter Property=""MinWidth"" Value=""200""/>
    <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""{x:Type ContextMenu}"">
          <Border Background=""__SURFACE__"" BorderBrush=""__MENUBORDER__"" BorderThickness=""1""
                  CornerRadius=""8"" Padding=""4"">
            <ScrollViewer CanContentScroll=""True"" VerticalScrollBarVisibility=""Auto""
                          HorizontalScrollBarVisibility=""Disabled"">
              <ItemsPresenter KeyboardNavigation.DirectionalNavigation=""Cycle""/>
            </ScrollViewer>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType=""{x:Type MenuItem}"">
    <Setter Property=""Foreground"" Value=""__TEXT__""/>
    <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""{x:Type MenuItem}"">
          <Grid>
            <Border x:Name=""bd"" Background=""Transparent"" CornerRadius=""5"" Margin=""1"">
              <Grid Margin=""8,6"">
                <Grid.ColumnDefinitions>
                  <ColumnDefinition Width=""26""/>
                  <ColumnDefinition Width=""*""/>
                  <ColumnDefinition Width=""Auto""/>
                  <ColumnDefinition Width=""16""/>
                </Grid.ColumnDefinitions>
                <ContentPresenter Grid.Column=""0"" ContentSource=""Icon"" VerticalAlignment=""Center""/>
                <TextBlock x:Name=""check"" Grid.Column=""0"" Text=""&#x2713;"" Foreground=""__ACCENT__""
                           FontWeight=""Bold"" VerticalAlignment=""Center"" Visibility=""Collapsed""/>
                <ContentPresenter Grid.Column=""1"" ContentSource=""Header"" VerticalAlignment=""Center""
                                  RecognizesAccessKey=""True""/>
                <TextBlock Grid.Column=""2"" Text=""{TemplateBinding InputGestureText}""
                           Foreground=""__MUTED__"" Margin=""18,0,4,0"" VerticalAlignment=""Center""/>
                <TextBlock x:Name=""arrow"" Grid.Column=""3"" Text=""&#x203A;"" Foreground=""__MUTED__""
                           FontSize=""14"" VerticalAlignment=""Center"" HorizontalAlignment=""Center""
                           Visibility=""Collapsed""/>
              </Grid>
            </Border>
            <Popup x:Name=""PART_Popup"" Placement=""Right"" HorizontalOffset=""-4"" VerticalOffset=""-6""
                   AllowsTransparency=""True"" Focusable=""False"" PopupAnimation=""Fade""
                   IsOpen=""{Binding IsSubmenuOpen, RelativeSource={RelativeSource TemplatedParent}}"">
              <Border Background=""__SURFACE__"" BorderBrush=""__MENUBORDER__"" BorderThickness=""1""
                      CornerRadius=""8"" Padding=""4"" MinWidth=""180"">
                <ScrollViewer CanContentScroll=""True"" VerticalScrollBarVisibility=""Auto""
                              HorizontalScrollBarVisibility=""Disabled"">
                  <ItemsPresenter
                                  KeyboardNavigation.DirectionalNavigation=""Cycle""/>
                </ScrollViewer>
              </Border>
            </Popup>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property=""IsHighlighted"" Value=""True"">
              <Setter TargetName=""bd"" Property=""Background"" Value=""__HOVER__""/>
            </Trigger>
            <Trigger Property=""IsChecked"" Value=""True"">
              <Setter TargetName=""check"" Property=""Visibility"" Value=""Visible""/>
            </Trigger>
            <Trigger Property=""HasItems"" Value=""True"">
              <Setter TargetName=""arrow"" Property=""Visibility"" Value=""Visible""/>
            </Trigger>
            <Trigger Property=""IsEnabled"" Value=""False"">
              <Setter Property=""Opacity"" Value=""0.45""/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType=""{x:Type Separator}"">
    <Setter Property=""Margin"" Value=""8,4""/>
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""{x:Type Separator}"">
          <Border Height=""1"" Background=""__MENUBORDER__""/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- ===== ToolTip ===== -->
  <Style TargetType=""{x:Type ToolTip}"">
    <Setter Property=""Background"" Value=""__SURFACE__""/>
    <Setter Property=""Foreground"" Value=""__TEXT__""/>
    <Setter Property=""FontSize"" Value=""12""/>
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""{x:Type ToolTip}"">
          <Border Background=""__SURFACE__"" BorderBrush=""__MENUBORDER__"" BorderThickness=""1""
                  CornerRadius=""6"" Padding=""9,5"">
            <ContentPresenter/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- ===== Tabs: Fluent pill + accent indicator ===== -->
  <Style TargetType=""{x:Type TabControl}"">
    <Setter Property=""Background"" Value=""Transparent""/>
    <Setter Property=""BorderThickness"" Value=""0""/>
    <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""{x:Type TabControl}"">
          <Grid>
            <Grid.RowDefinitions>
              <RowDefinition Height=""Auto""/>
              <RowDefinition Height=""*""/>
            </Grid.RowDefinitions>
            <TabPanel Grid.Row=""0"" IsItemsHost=""True"" Margin=""0,0,0,6""/>
            <Border Grid.Row=""1"" Background=""__SURFACE__"" BorderBrush=""__MENUBORDER__""
                    BorderThickness=""1"" CornerRadius=""8"">
              <ContentPresenter ContentSource=""SelectedContent""/>
            </Border>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType=""{x:Type TabItem}"">
    <Setter Property=""Foreground"" Value=""__MUTED__""/>
    <Setter Property=""FontSize"" Value=""12.5""/>
    <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""{x:Type TabItem}"">
          <Grid Margin=""0,0,4,0"">
            <Border x:Name=""bd"" Background=""Transparent"" CornerRadius=""6"" Padding=""14,7"">
              <ContentPresenter ContentSource=""Header"" VerticalAlignment=""Center""
                                HorizontalAlignment=""Center"" RecognizesAccessKey=""True""/>
            </Border>
            <Border x:Name=""indicator"" Height=""3"" CornerRadius=""2"" Background=""__ACCENT__""
                    VerticalAlignment=""Bottom"" Margin=""14,0,14,1"" Visibility=""Collapsed""/>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property=""IsMouseOver"" Value=""True"">
              <Setter TargetName=""bd"" Property=""Background"" Value=""__HOVER__""/>
              <Setter Property=""Foreground"" Value=""__TEXT__""/>
            </Trigger>
            <Trigger Property=""IsSelected"" Value=""True"">
              <Setter TargetName=""bd"" Property=""Background"" Value=""__SELECTED__""/>
              <Setter TargetName=""indicator"" Property=""Visibility"" Value=""Visible""/>
              <Setter Property=""Foreground"" Value=""__TEXT__""/>
              <Setter Property=""FontWeight"" Value=""SemiBold""/>
            </Trigger>
            <Trigger Property=""IsEnabled"" Value=""False"">
              <Setter Property=""Opacity"" Value=""0.45""/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- ===== ListBox ===== -->
  <Style TargetType=""{x:Type ListBox}"">
    <Setter Property=""Background"" Value=""__SURFACE__""/>
    <Setter Property=""Foreground"" Value=""__TEXT__""/>
    <Setter Property=""BorderBrush"" Value=""__MENUBORDER__""/>
    <Setter Property=""BorderThickness"" Value=""1""/>
    <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""{x:Type ListBox}"">
          <Border Background=""{TemplateBinding Background}""
                  BorderBrush=""{TemplateBinding BorderBrush}""
                  BorderThickness=""{TemplateBinding BorderThickness}""
                  CornerRadius=""8"" Padding=""4"">
            <ScrollViewer Focusable=""False"">
              <ItemsPresenter/>
            </ScrollViewer>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType=""{x:Type ListBoxItem}"">
    <Setter Property=""Foreground"" Value=""__TEXT__""/>
    <Setter Property=""Padding"" Value=""10,7""/>
    <Setter Property=""FocusVisualStyle"" Value=""{x:Null}""/>
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""{x:Type ListBoxItem}"">
          <Border x:Name=""bd"" Background=""Transparent"" CornerRadius=""6"" Margin=""1""
                  Padding=""{TemplateBinding Padding}"">
            <ContentPresenter VerticalAlignment=""Center""/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property=""IsMouseOver"" Value=""True"">
              <Setter TargetName=""bd"" Property=""Background"" Value=""__HOVER__""/>
            </Trigger>
            <Trigger Property=""IsSelected"" Value=""True"">
              <Setter TargetName=""bd"" Property=""Background"" Value=""__SELECTED__""/>
              <Setter Property=""FontWeight"" Value=""SemiBold""/>
            </Trigger>
            <Trigger Property=""IsEnabled"" Value=""False"">
              <Setter Property=""Opacity"" Value=""0.45""/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <!-- ===== ProgressBar ===== -->
  <Style TargetType=""{x:Type ProgressBar}"">
    <Setter Property=""Height"" Value=""6""/>
    <Setter Property=""Foreground"" Value=""__ACCENT__""/>
    <Setter Property=""Background"" Value=""__SUBTLE__""/>
    <Setter Property=""Template"">
      <Setter.Value>
        <ControlTemplate TargetType=""{x:Type ProgressBar}"">
          <Grid>
            <Border x:Name=""PART_Track"" Background=""{TemplateBinding Background}"" CornerRadius=""3""/>
            <Border x:Name=""PART_Indicator"" Background=""{TemplateBinding Foreground}""
                    CornerRadius=""3"" HorizontalAlignment=""Left""/>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";

        public static Button CreateButton(string text, bool isPrimary, RoutedEventHandler onClick)
        {
            return CreateStyledButton(
                text,
                isPrimary ? Primary : BgSurface,
                isPrimary ? PrimaryText : TextMain,
                isPrimary ? Primary : BorderLight,
                isPrimary ? PrimaryHover : BgSubtle,
                onClick);
        }

        public static Button CreateSmallButton(string text, Brush bg, Brush fg, Brush border, RoutedEventHandler onClick)
        {
            Button btn = CreateStyledButton(text, bg, fg, border, IsDarkMode ? FreezeBrush("#273549") : BgSubtle, onClick);
            btn.Padding = new Thickness(9, 4, 9, 5);
            btn.FontSize = 11.5;
            return btn;
        }

        private static Button CreateStyledButton(
            string text,
            Brush background,
            Brush foreground,
            Brush borderBrush,
            Brush hoverBackground,
            RoutedEventHandler onClick)
        {
            Button btn = new Button();
            btn.Content = text;
            btn.FontFamily = MainFont;
            btn.FontSize = 12.5;
            btn.FontWeight = FontWeights.SemiBold;
            btn.Foreground = foreground;
            btn.Background = background;
            btn.BorderBrush = borderBrush;
            btn.BorderThickness = new Thickness(1);
            btn.Padding = new Thickness(13, 7, 13, 7);
            btn.Cursor = Cursors.Hand;
            btn.FocusVisualStyle = null;
            btn.VerticalContentAlignment = VerticalAlignment.Center;
            btn.HorizontalContentAlignment = HorizontalAlignment.Center;

            ControlTemplate tpl = new ControlTemplate(typeof(Button));
            FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
            border.Name = "bd";
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Button.BorderBrushProperty));
            border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Button.BorderThicknessProperty));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Button.PaddingProperty));

            FrameworkElementFactory presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);
            tpl.VisualTree = border;

            Trigger hover = new Trigger();
            hover.Property = UIElement.IsMouseOverProperty;
            hover.Value = true;
            hover.Setters.Add(new Setter(Border.BackgroundProperty, hoverBackground, "bd"));
            tpl.Triggers.Add(hover);

            Trigger pressed = new Trigger();
            pressed.Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty;
            pressed.Value = true;
            pressed.Setters.Add(new Setter(Border.BackgroundProperty, hoverBackground, "bd"));
            pressed.Setters.Add(new Setter(UIElement.OpacityProperty, 0.82, "bd"));
            tpl.Triggers.Add(pressed);

            Trigger focused = new Trigger();
            focused.Property = UIElement.IsKeyboardFocusedProperty;
            focused.Value = true;
            focused.Setters.Add(new Setter(Border.BorderBrushProperty, Primary, "bd"));
            tpl.Triggers.Add(focused);

            Trigger disabled = new Trigger();
            disabled.Property = UIElement.IsEnabledProperty;
            disabled.Value = false;
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45, "bd"));
            tpl.Triggers.Add(disabled);

            btn.Template = tpl;
            if (onClick != null) btn.Click += onClick;
            return btn;
        }

        public static TextBox CreateTextBox(bool isLtr)
        {
            TextBox tb = new TextBox();
            tb.FontFamily = MainFont;
            tb.FontSize = 12.5;
            tb.Foreground = TextMain;
            tb.CaretBrush = TextMain;
            tb.Background = InputBrush();
            tb.BorderBrush = InputBorderBrush();
            tb.BorderThickness = new Thickness(1);
            tb.Padding = new Thickness(9, 6, 9, 6);
            tb.VerticalContentAlignment = VerticalAlignment.Center;
            tb.FlowDirection = isLtr ? FlowDirection.LeftToRight : FlowDirection.RightToLeft;
            return tb;
        }

        public static PasswordBox CreatePasswordBox()
        {
            PasswordBox pb = new PasswordBox();
            pb.FontFamily = MainFont;
            pb.FontSize = 12.5;
            pb.Foreground = TextMain;
            pb.Background = InputBrush();
            pb.BorderBrush = InputBorderBrush();
            pb.BorderThickness = new Thickness(1);
            pb.Padding = new Thickness(9, 6, 9, 6);
            pb.FlowDirection = FlowDirection.LeftToRight;
            return pb;
        }

        public static CheckBox CreateCheckBox(string text, bool isChecked)
        {
            CheckBox cb = new CheckBox();
            cb.Content = text;
            cb.IsChecked = isChecked;
            cb.FontFamily = MainFont;
            cb.FontSize = 12.5;
            cb.Foreground = TextMain;
            cb.VerticalContentAlignment = VerticalAlignment.Center;
            cb.Margin = new Thickness(0, 4, 0, 4);
            return cb;
        }

        public static ComboBox CreateComboBox()
        {
            ComboBox cb = new ComboBox();
            cb.FontFamily = MainFont;
            cb.FontSize = 12.5;
            cb.Padding = new Thickness(8, 4, 8, 4);
            cb.Foreground = TextMain;
            cb.Background = InputBrush();
            cb.BorderBrush = InputBorderBrush();
            cb.FocusVisualStyle = null;
            cb.BorderThickness = new Thickness(1);
            // Custom closed-box template so it follows Light/Dark (native box stays white)
            ControlTemplate tpl = new ControlTemplate(typeof(ComboBox));
            FrameworkElementFactory grid = new FrameworkElementFactory(typeof(Grid));
            FrameworkElementFactory bd = new FrameworkElementFactory(typeof(Border));
            bd.Name = "bd";
            bd.SetValue(Border.BackgroundProperty, InputBrush());
            bd.SetValue(Border.BorderBrushProperty, InputBorderBrush());
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
            grid.AppendChild(bd);
            FrameworkElementFactory cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(ComboBox.SelectionBoxItemProperty));
            cp.SetValue(FrameworkElement.MarginProperty, new Thickness(10, 5, 26, 5));
            cp.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            grid.AppendChild(cp);
            FrameworkElementFactory arrow = new FrameworkElementFactory(typeof(TextBlock));
            arrow.SetValue(TextBlock.TextProperty, "\u25BE");
            arrow.SetValue(TextBlock.ForegroundProperty, TextMuted);
            arrow.SetValue(TextBlock.FontSizeProperty, 12.0);
            arrow.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
            arrow.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            arrow.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
            grid.AppendChild(arrow);
            FrameworkElementFactory toggle = new FrameworkElementFactory(typeof(System.Windows.Controls.Primitives.ToggleButton));
            System.Windows.Data.Binding tb = new System.Windows.Data.Binding("IsDropDownOpen");
            tb.RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent);
            tb.Mode = System.Windows.Data.BindingMode.TwoWay;
            toggle.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, tb);
            toggle.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            toggle.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Stretch);
            toggle.SetValue(UIElement.FocusableProperty, false);
            toggle.SetValue(System.Windows.Controls.Primitives.ToggleButton.ClickModeProperty, System.Windows.Controls.ClickMode.Press);
            ControlTemplate toggleTpl = new ControlTemplate(typeof(System.Windows.Controls.Primitives.ToggleButton));
            FrameworkElementFactory toggleBd = new FrameworkElementFactory(typeof(Border));
            toggleBd.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            toggleTpl.VisualTree = toggleBd;
            toggle.SetValue(System.Windows.Controls.Primitives.ToggleButton.TemplateProperty, toggleTpl);
            grid.AppendChild(toggle);
            FrameworkElementFactory popup = new FrameworkElementFactory(typeof(System.Windows.Controls.Primitives.Popup));
            System.Windows.Data.Binding pb = new System.Windows.Data.Binding("IsDropDownOpen");
            pb.RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent);
            pb.Mode = System.Windows.Data.BindingMode.TwoWay;
            popup.SetBinding(System.Windows.Controls.Primitives.Popup.IsOpenProperty, pb);
            popup.SetValue(System.Windows.Controls.Primitives.Popup.StaysOpenProperty, false);
            popup.SetValue(System.Windows.Controls.Primitives.Popup.PlacementProperty, System.Windows.Controls.Primitives.PlacementMode.Bottom);
            popup.SetValue(System.Windows.Controls.Primitives.Popup.AllowsTransparencyProperty, true);
            popup.SetValue(System.Windows.Controls.Primitives.Popup.HorizontalOffsetProperty, 0.0);
            popup.SetValue(System.Windows.Controls.Primitives.Popup.VerticalOffsetProperty, 0.0);
            FrameworkElementFactory popBd = new FrameworkElementFactory(typeof(Border));
            popBd.SetValue(Border.BackgroundProperty, BgSurface);
            popBd.SetValue(Border.BorderBrushProperty, InputBorderBrush());
            popBd.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            popBd.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
            popBd.SetValue(Border.PaddingProperty, new Thickness(4));
            System.Windows.Data.Binding mw = new System.Windows.Data.Binding("ActualWidth");
            mw.RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent);
            popBd.SetBinding(FrameworkElement.MinWidthProperty, mw);
            FrameworkElementFactory popScroll = new FrameworkElementFactory(typeof(ScrollViewer));
            popScroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
            popScroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            popScroll.SetValue(FrameworkElement.MaxHeightProperty, 320.0);
            popScroll.SetValue(UIElement.FocusableProperty, false);
            FrameworkElementFactory items = new FrameworkElementFactory(typeof(ItemsPresenter));
            popScroll.AppendChild(items);
            popBd.AppendChild(popScroll);
            popup.AppendChild(popBd);
            grid.AppendChild(popup);
            tpl.VisualTree = grid;
            Trigger cbHover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            cbHover.Setters.Add(new Setter(Border.BorderBrushProperty, Primary, "bd"));
            tpl.Triggers.Add(cbHover);
            Trigger cbOpen = new Trigger { Property = ComboBox.IsDropDownOpenProperty, Value = true };
            cbOpen.Setters.Add(new Setter(Border.BorderBrushProperty, Primary, "bd"));
            tpl.Triggers.Add(cbOpen);
            Trigger cbFocus = new Trigger { Property = UIElement.IsKeyboardFocusWithinProperty, Value = true };
            cbFocus.Setters.Add(new Setter(Border.BorderBrushProperty, Primary, "bd"));
            tpl.Triggers.Add(cbFocus);
            Trigger cbDisabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            cbDisabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.5, "bd"));
            tpl.Triggers.Add(cbDisabled);
            cb.Template = tpl;
            return cb;
        }

        public static Border CreateBadge(string text, Brush bg, Brush fg)
        {
            Border b = new Border();
            b.Background = bg;
            b.CornerRadius = new CornerRadius(10);
            b.Padding = new Thickness(7, 2, 7, 2);
            b.VerticalAlignment = VerticalAlignment.Center;
            TextBlock t = new TextBlock();
            t.Text = text;
            t.FontFamily = MainFont;
            t.FontSize = 11;
            t.FontWeight = FontWeights.SemiBold;
            t.Foreground = fg;
            b.Child = t;
            return b;
        }

        public static FrameworkElement CreateAppLogo(double size)
        {
            try
            {
                string p = global::System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets", IsDarkMode ? "icon-256.png" : "icon-light-512.png");
                return new System.Windows.Controls.Image
                {
                    Source = LoadCachedImage(p),
                    Width = size,
                    Height = size,
                    Margin = new Thickness(0, 0, 10, 0)
                };
            }
            catch
            {
                return new Border { Width = size, Height = size, Background = Primary, CornerRadius = new CornerRadius(size * 0.26), Margin = new Thickness(0, 0, 10, 0) };
            }
        }

        public static Border CreateFileTypeBadge(string fileName)
        {
            string ext = "";
            try { ext = System.IO.Path.GetExtension(fileName ?? "").TrimStart('.').ToUpperInvariant(); } catch { }
            string label = "FILE";
            Brush bg = BgSubtle;
            Brush fg = TextMuted;

            if (ext == "ZIP" || ext == "RAR" || ext == "7Z" || ext == "TAR" || ext == "GZ")
            { label = "ZIP"; bg = AmberSoft; fg = Amber; }
            else if (ext == "PDF" || ext == "DOC" || ext == "DOCX" || ext == "TXT" || ext == "EPUB")
            { label = string.IsNullOrEmpty(ext) ? "DOC" : ext.Substring(0, Math.Min(3, ext.Length)); bg = RedSoft; fg = Red; }
            else if (ext == "MP4" || ext == "MKV" || ext == "AVI" || ext == "MOV" || ext == "WEBM")
            { label = "VID"; bg = BlueSoft; fg = Blue; }
            else if (ext == "MP3" || ext == "WAV" || ext == "FLAC" || ext == "M4A" || ext == "OGG")
            { label = "AUD"; bg = PurpleSoft; fg = Purple; }
            else if (ext == "EXE" || ext == "MSI" || ext == "ISO" || ext == "MSIX")
            { label = "APP"; bg = PrimarySoft; fg = Primary; }
            else if (ext == "JPG" || ext == "JPEG" || ext == "PNG" || ext == "WEBP" || ext == "GIF")
            { label = "IMG"; bg = GreenSoft; fg = Green; }
            else if (!string.IsNullOrEmpty(ext))
            { label = ext.Length > 4 ? ext.Substring(0, 4) : ext; }

            Border b = new Border();
            b.Width = 42;
            b.Height = 42;
            b.CornerRadius = new CornerRadius(10);
            b.Background = bg;
            b.VerticalAlignment = VerticalAlignment.Center;

            TextBlock tb = new TextBlock();
            tb.Text = label;
            tb.FontFamily = MainFont;
            tb.FontSize = 11;
            tb.FontWeight = FontWeights.Bold;
            tb.Foreground = fg;
            tb.HorizontalAlignment = HorizontalAlignment.Center;
            tb.VerticalAlignment = VerticalAlignment.Center;
            b.Child = tb;
            return b;
        }

        public static Brush GetStatusBg(DownloadStatus status)
        {
            switch (status)
            {
                case DownloadStatus.Downloading:
                case DownloadStatus.Probing:
                case DownloadStatus.Merging:
                    return PrimarySoft;
                case DownloadStatus.Queued:
                    return BlueSoft;
                case DownloadStatus.Paused:
                    return AmberSoft;
                case DownloadStatus.Completed:
                    return GreenSoft;
                case DownloadStatus.Failed:
                case DownloadStatus.Cancelled:
                    return RedSoft;
                default:
                    return BgSubtle;
            }
        }

        public static Brush GetStatusFg(DownloadStatus status)
        {
            switch (status)
            {
                case DownloadStatus.Downloading:
                case DownloadStatus.Probing:
                case DownloadStatus.Merging:
                    return Primary;
                case DownloadStatus.Queued:
                    return Blue;
                case DownloadStatus.Paused:
                    return Amber;
                case DownloadStatus.Completed:
                    return Green;
                case DownloadStatus.Failed:
                case DownloadStatus.Cancelled:
                    return Red;
                default:
                    return TextMuted;
            }
        }

        public static ImageSource LoadAppIconSource()
        {
            try
            {
                string exeDir = AppDomain.CurrentDomain.BaseDirectory;
                string icoPath = global::System.IO.Path.Combine(exeDir, "assets", "sharaf-downloader.ico");
                if (!File.Exists(icoPath)) icoPath = global::System.IO.Path.Combine(exeDir, "assets", "masar.ico");
                if (File.Exists(icoPath))
                {
                    return System.Windows.Media.Imaging.BitmapFrame.Create(
                        new Uri(icoPath, UriKind.Absolute),
                        System.Windows.Media.Imaging.BitmapCreateOptions.None,
                        System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
                }
            }
            catch { }
            return null;
        }

        public static System.Drawing.Icon LoadTrayIcon()
        {
            try
            {
                string exeDir = AppDomain.CurrentDomain.BaseDirectory;
                string icoPath = global::System.IO.Path.Combine(exeDir, "assets", "sharaf-downloader.ico");
                if (!File.Exists(icoPath)) icoPath = global::System.IO.Path.Combine(exeDir, "assets", "masar.ico");
                if (File.Exists(icoPath))
                {
                    return new System.Drawing.Icon(icoPath);
                }
            }
            catch { }
            return System.Drawing.SystemIcons.Application;
        }
        // ---------- Windows 11 Fluent window frame ----------
        // Custom title bar over the DWM Mica backdrop: themed navy (dark) /
        // papyrus (light) with a slight transparency, Fluent caption
        // buttons (red X hover, maximize/restore glyph swap, snap-layout
        // hit test on maximize), rounded corners, drag/double-click/resize
        // via WindowChrome. Caption buttons stay on the physical right in
        // both LTR and RTL, exactly like the native frame did.
        private class ChromeState
        {
            public Button MaxButton;
            public Border Wrapper;
            public bool Hooked;
        }

        private static readonly System.Collections.Generic.Dictionary<Window, ChromeState> _chromeStates =
            new System.Collections.Generic.Dictionary<Window, ChromeState>();

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        private static void ApplyDwmFrame(Window window)
        {
            try
            {
                IntPtr hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;
                int dark = IsDarkMode ? 1 : 0;
                DwmSetWindowAttribute(hwnd, 20, ref dark, 4);          // USE_IMMERSIVE_DARK_MODE
                int corner = 2;                                        // DWMWCP_ROUND
                DwmSetWindowAttribute(hwnd, 33, ref corner, 4);        // WINDOW_CORNER_PREFERENCE
                int backdrop = 1;                                      // DWMSBT_NONE: no Mica reflection bleeding into the caption corner
                DwmSetWindowAttribute(hwnd, 38, ref backdrop, 4);      // SYSTEMBACKDROP_TYPE
                int border = IsDarkMode ? 0x2F6D8A : 0x8FC4D8;        // COLORREF BGR: subtle gold
                DwmSetWindowAttribute(hwnd, 34, ref border, 4);        // BORDER_COLOR
            }
            catch { }
        }

        private static Button CreateCaptionButton(string glyph, bool isClose, RoutedEventHandler onClick)
        {
            Button btn = new Button();
            btn.Content = glyph;
            btn.Width = 46;
            btn.Height = 36;
            btn.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
            btn.FontSize = 10;
            btn.Foreground = TextMain;
            btn.Background = Brushes.Transparent;
            btn.BorderThickness = new Thickness(0);
            btn.Padding = new Thickness(0);
            btn.Focusable = false;
            btn.FocusVisualStyle = null;
            btn.VerticalContentAlignment = VerticalAlignment.Center;
            btn.HorizontalContentAlignment = HorizontalAlignment.Center;
            WindowChrome.SetIsHitTestVisibleInChrome(btn, true);

            ControlTemplate tpl = new ControlTemplate(typeof(Button));
            FrameworkElementFactory border = new FrameworkElementFactory(typeof(Border));
            border.Name = "bd";
            border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            FrameworkElementFactory presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(presenter);
            tpl.VisualTree = border;

            Brush hoverBg = isClose
                ? FreezeBrush("#E81123")
                : FreezeBrush(IsDarkMode ? "#26FFFFFF" : "#1A14263F");
            Trigger hover = new Trigger();
            hover.Property = UIElement.IsMouseOverProperty;
            hover.Value = true;
            hover.Setters.Add(new Setter(Border.BackgroundProperty, hoverBg, "bd"));
            if (isClose) hover.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
            tpl.Triggers.Add(hover);

            Trigger pressed = new Trigger();
            pressed.Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty;
            pressed.Value = true;
            pressed.Setters.Add(new Setter(Border.BackgroundProperty,
                isClose ? FreezeBrush("#C50F1F") : FreezeBrush(IsDarkMode ? "#40FFFFFF" : "#3314263F"), "bd"));
            if (isClose) pressed.Setters.Add(new Setter(Control.ForegroundProperty, Brushes.White));
            tpl.Triggers.Add(pressed);

            btn.Template = tpl;
            if (onClick != null) btn.Click += onClick;
            return btn;
        }

        // Pharaonic strip for every window/tab/dialog (user order
        // 2026-12-25: every tab takes the same pharaonic organisation
        // and shape). Same artwork as the main window: winged scarab
        // centred complete top-to-bottom, glyph bands repeated to fill.
        public static FrameworkElement CreatePharaonicStrip(double height)
        {
            Border host = new Border
            {
                Height = height,
                Background = BgApp,
                BorderBrush = FreezeBrush(IsDarkMode ? "#338A6D2F" : "#33A8841C"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                FlowDirection = FlowDirection.LeftToRight
            };
            try
            {
                string suffix = IsDarkMode ? "dark" : "light";
                string dir = global::System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "assets");
                Grid g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Func<string, bool, Border> band = delegate(string file, bool anchorRight)
                {
                    var bmp = LoadCachedImage(global::System.IO.Path.Combine(dir, file));
                    double tile = height * bmp.PixelWidth / bmp.PixelHeight;
                    return new Border
                    {
                        Background = new ImageBrush(bmp)
                        {
                            TileMode = TileMode.FlipX,
                            ViewportUnits = BrushMappingMode.Absolute,
                            Viewport = new Rect(0, 0, tile, height),
                            Stretch = Stretch.Fill,
                            AlignmentX = anchorRight ? AlignmentX.Right : AlignmentX.Left,
                            AlignmentY = AlignmentY.Center
                        }
                    };
                };
                Border left = band("strip-left-" + suffix + ".png", true);
                Grid.SetColumn(left, 0); g.Children.Add(left);
                var center = new System.Windows.Controls.Image
                {
                    Source = LoadCachedImage(global::System.IO.Path.Combine(dir, "strip-center-" + suffix + ".png")),
                    Height = height,
                    Margin = new Thickness(-7, 0, -7, 0),
                    Stretch = Stretch.Uniform
                };
                Grid.SetColumn(center, 1); g.Children.Add(center);
                Border right = band("strip-right-" + suffix + ".png", false);
                Grid.SetColumn(right, 2); g.Children.Add(right);
                host.Child = g;
            }
            catch
            {
                host.Child = new TextBlock
                {
                    Text = "𓆣", FontSize = 26, Foreground = Primary,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }
            return host;
        }

        public static FrameworkElement WrapWithFluentTitleBar(Window window, FrameworkElement content)
        {
            bool canResize = window.ResizeMode == ResizeMode.CanResize ||
                             window.ResizeMode == ResizeMode.CanResizeWithGrip;
            if (WindowChrome.GetWindowChrome(window) == null)
            {
                WindowChrome chrome = new WindowChrome();
                chrome.CaptionHeight = 36;
                chrome.ResizeBorderThickness = canResize ? new Thickness(6) : new Thickness(0);
                chrome.GlassFrameThickness = new Thickness(-1);
                chrome.CornerRadius = new CornerRadius(8);
                chrome.UseAeroCaptionButtons = false;
                WindowChrome.SetWindowChrome(window, chrome);
            }
            window.Background = BgApp;

            ChromeState state;
            if (!_chromeStates.TryGetValue(window, out state))
            {
                state = new ChromeState();
                _chromeStates[window] = state;
                Window w = window;
                window.SourceInitialized += delegate { ApplyDwmFrame(w); HookChromeMessages(w); };
                window.Closed += delegate { _chromeStates.Remove(w); };
                window.StateChanged += delegate { UpdateChromeForState(w); };
            }
            ApplyDwmFrame(window);

            // Title bar (physical LTR so caption buttons stay right in RTL)
            Grid bar = new Grid { Height = 36, FlowDirection = FlowDirection.LeftToRight };
            // Fully opaque themed title bar: the earlier semi-transparent
            // bar let a coloured reflection show around the caption
            // buttons (top-right corner looked old/dirty to the user).
            bar.Background = FreezeBrush(IsDarkMode ? "#0A1A33" : "#F7F0DC");
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            FrameworkElement logo = CreateAppLogo(18);
            logo.Margin = new Thickness(12, 0, 8, 0);
            logo.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(logo, 0);
            bar.Children.Add(logo);

            TextBlock title = new TextBlock
            {
                Text = window.Title,
                FontFamily = MainFont,
                FontSize = 12.5,
                Foreground = TextMain,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetColumn(title, 1);
            bar.Children.Add(title);

            StackPanel buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
            if (canResize)
            {
                Button minBtn = CreateCaptionButton("\uE921", false, delegate
                {
                    window.WindowState = WindowState.Minimized;
                });
                buttons.Children.Add(minBtn);
                Button maxBtn = CreateCaptionButton(
                    window.WindowState == WindowState.Maximized ? "\uE923" : "\uE922", false,
                    delegate { ToggleMaximize(window); });
                state.MaxButton = maxBtn;
                buttons.Children.Add(maxBtn);
            }
            else
            {
                state.MaxButton = null;
            }
            Button closeBtn = CreateCaptionButton("\uE8BB", true, delegate { window.Close(); });
            buttons.Children.Add(closeBtn);
            Grid.SetColumn(buttons, 2);
            bar.Children.Add(buttons);

            Border barBorder = new Border
            {
                Child = bar,
                BorderBrush = FreezeBrush(IsDarkMode ? "#338A6D2F" : "#33A8841C"),
                BorderThickness = new Thickness(0, 0, 0, 1)
            };
            DockPanel.SetDock(barBorder, Dock.Top);

            Border contentHost = new Border { Background = BgApp, Child = content };

            DockPanel wrapper = new DockPanel { LastChildFill = true };
            wrapper.Children.Add(barBorder);
            // Every dialog/tab gets the same pharaonic strip as the main
            // window (which already carries its own taller strip).
            if (!(window is MainWindow))
            {
                FrameworkElement strip = CreatePharaonicStrip(46);
                DockPanel.SetDock(strip, Dock.Top);
                wrapper.Children.Add(strip);
            }
            wrapper.Children.Add(contentHost);

            Border outer = new Border
            {
                Child = wrapper,
                Background = BgApp,
                BorderBrush = Primary,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8)
            };
            state.Wrapper = outer;
            UpdateChromeForState(window);
            return outer;
        }

        // Themed replacement for native MessageBox (user order
        // 2026-12-25: dialog takes the same colours the program takes,
        // Dark or Light — no white old-Windows box). Also normalises
        // literal \n sequences to real line breaks.
        public static MessageBoxResult ShowMessage(Window owner, string text, string caption,
            MessageBoxButton buttons, MessageBoxImage image)
        {
            string body = (text ?? "")
                .Replace("\\r\\n", "\n").Replace("\\n", "\n").Replace("\\r", "\n");
            MessageBoxResult result = buttons == MessageBoxButton.YesNo ? MessageBoxResult.No
                : buttons == MessageBoxButton.OKCancel ? MessageBoxResult.Cancel
                : MessageBoxResult.OK;

            Window dlg = new Window
            {
                Title = caption ?? "Sharaf Downloader",
                Width = 460,
                SizeToContent = SizeToContent.Height,
                MinHeight = 170,
                MaxHeight = 560,
                ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = owner != null
                    ? WindowStartupLocation.CenterOwner
                    : WindowStartupLocation.CenterScreen,
                ShowInTaskbar = false,
                Background = BgApp,
                Foreground = TextMain,
                FontFamily = MainFont,
                FlowDirection = Loc.Direction
            };
            if (owner != null && owner.IsVisible) dlg.Owner = owner;
            InstallFluentStyles();

            Grid root = new Grid { Margin = new Thickness(20, 18, 20, 16) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            Grid msgRow = new Grid();
            msgRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            msgRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            string glyph = image == MessageBoxImage.Error ? "\uE783"
                : image == MessageBoxImage.Warning ? "\uE7BA"
                : image == MessageBoxImage.Question ? "\uE9CE" : "\uE946";
            Brush glyphBrush = image == MessageBoxImage.Error ? Red
                : image == MessageBoxImage.Warning ? Amber : Primary;
            Border iconBadge = new Border
            {
                Width = 42, Height = 42,
                CornerRadius = new CornerRadius(21),
                Background = PrimarySoft,
                BorderBrush = Primary,
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock
                {
                    Text = glyph,
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 19,
                    Foreground = glyphBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetColumn(iconBadge, 0);
            msgRow.Children.Add(iconBadge);

            StackPanel texts = new StackPanel();
            texts.Children.Add(new TextBlock
            {
                Text = caption ?? "Sharaf Downloader",
                FontSize = 15,
                FontWeight = FontWeights.SemiBold,
                Foreground = TextMain,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });
            texts.Children.Add(new TextBlock
            {
                Text = body,
                FontSize = 13,
                LineHeight = 20,
                Foreground = TextMain,
                TextWrapping = TextWrapping.Wrap
            });
            Grid.SetColumn(texts, 1);
            msgRow.Children.Add(texts);
            Grid.SetRow(msgRow, 0);
            root.Children.Add(msgRow);

            StackPanel btnRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0)
            };
            Action<string, MessageBoxResult, bool> addBtn = delegate(string label, MessageBoxResult value, bool primary)
            {
                Button b = CreateButton(label, primary, delegate
                {
                    result = value;
                    dlg.DialogResult = true;
                });
                b.MinWidth = 92;
                b.Margin = new Thickness(8, 0, 0, 0);
                if (primary) { b.IsDefault = true; }
                btnRow.Children.Add(b);
            };
            if (buttons == MessageBoxButton.YesNo)
            {
                addBtn(Loc.T("نعم", "Yes"), MessageBoxResult.Yes, true);
                addBtn(Loc.T("لا", "No"), MessageBoxResult.No, false);
            }
            else if (buttons == MessageBoxButton.OKCancel)
            {
                addBtn(Loc.T("موافق", "OK"), MessageBoxResult.OK, true);
                addBtn(Loc.T("إلغاء", "Cancel"), MessageBoxResult.Cancel, false);
            }
            else
            {
                addBtn(Loc.T("موافق", "OK"), MessageBoxResult.OK, true);
            }
            Grid.SetRow(btnRow, 1);
            root.Children.Add(btnRow);

            Border frame = new Border
            {
                Background = BgSurface,
                BorderBrush = Primary,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Child = root
            };
            dlg.Content = WrapWithFluentTitleBar(dlg, frame);
            dlg.ShowDialog();
            return result;
        }

        private static void ToggleMaximize(Window window)
        {
            window.WindowState = window.WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
        }

        private static void UpdateChromeForState(Window window)
        {
            ChromeState state;
            if (!_chromeStates.TryGetValue(window, out state)) return;
            if (state.MaxButton != null)
                state.MaxButton.Content = window.WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
            if (state.Wrapper != null)
                state.Wrapper.Padding = window.WindowState == WindowState.Maximized
                    ? new Thickness(7) : new Thickness(0);
        }

        // Snap-layouts support: report the maximize button as HTMAXBUTTON so
        // Windows 11 shows the snap flyout on hover, and toggle on release.
        private static void HookChromeMessages(Window window)
        {
            ChromeState state;
            if (!_chromeStates.TryGetValue(window, out state) || state.Hooked) return;
            IntPtr hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            HwndSource source = HwndSource.FromHwnd(hwnd);
            if (source == null) return;
            state.Hooked = true;
            source.AddHook(delegate(IntPtr h, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
            {
                const int WM_NCHITTEST = 0x0084;
                const int WM_NCLBUTTONUP = 0x00A2;
                const int HTMAXBUTTON = 9;
                ChromeState st;
                if (!_chromeStates.TryGetValue(window, out st) || st.MaxButton == null)
                    return IntPtr.Zero;
                if (msg == WM_NCHITTEST)
                {
                    int x = (short)(lParam.ToInt64() & 0xFFFF);
                    int y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
                    try
                    {
                        Point p = st.MaxButton.PointFromScreen(new Point(x, y));
                        if (p.X >= 0 && p.Y >= 0 && p.X < st.MaxButton.ActualWidth && p.Y < st.MaxButton.ActualHeight)
                        {
                            handled = true;
                            return new IntPtr(HTMAXBUTTON);
                        }
                    }
                    catch { }
                }
                else if (msg == WM_NCLBUTTONUP && wParam.ToInt64() == HTMAXBUTTON)
                {
                    handled = true;
                    ToggleMaximize(window);
                }
                return IntPtr.Zero;
            });
        }

    }
}
