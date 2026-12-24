using System;
using System.Windows;
using System.Windows.Media;

namespace Halobar;

/// <summary>Brushes for the active style. Call Apply() whenever settings change.</summary>
internal static class Theme
{
    public static Brush Fg = Brushes.White, FgDim = Brushes.Gray, PillBg = Brushes.Black, PillBorder = Brushes.Gray,
        TileBg = Brushes.Black, Accent = Brushes.DodgerBlue, PopupBg = Brushes.Black, Hover = Brushes.Gray;
    public static Color AccentColor = Colors.DodgerBlue;
    public static double PillBorderThickness = 1, PillCornerScale = 0.5, PillShadowOpacity = 0.32;
    public static Color PillShadowColor = Colors.Black;

    public static readonly (string Name, string TopHex, string BottomHex)[] Styles =
    {
        ("Glass",    "#8C3A3A4A", "#8C14141E"),
        ("Dark",     "#F0242429", "#F01A1A1F"),
        ("Light",    "#F2FFFFFF", "#E6F1F1F6"),
        ("Midnight", "#F0101530", "#F00A0D20"),
        ("Aurora",   "#E00F3B3E", "#E02A1548"),
        ("Sunset",   "#E04A1942", "#E0C85A32"),
        ("Neon",     "#EE0B0E17", "#EE181E34"),
        ("Ocean",    "#E60C2D48", "#E60A4A5E"),
        ("Frosted",  "#CCFFFFFF", "#B8DCE8FF"),
    };

    public static readonly (string Name, string Hex)[] Accents =
    {
        ("Periwinkle", "#7C9CFF"), ("Mint", "#4ADE9A"), ("Coral", "#FF7A6B"), ("Amber", "#FFB84D"),
        ("Violet", "#A78BFA"), ("Rose", "#F472B6"), ("Sky", "#38BDF8"),
    };

    private static string? menuStyleFor;

    /// <summary>Windows 11 look for every right-click menu in the app: rounded flyout, soft shadow, rounded hover rows.</summary>
    private static void InstallMenuStyle(Settings s)
    {
        var app = Application.Current;
        if (app == null || menuStyleFor == s.Style) return;
        menuStyleFor = s.Style;
        bool light = s.Style is "Light" or "Frosted";
        string bg = light ? "#F9F9F9" : "#2C2C2C", border = light ? "#E0E0E0" : "#454545", hover = light ? "#EAEAEA" : "#3D3D3D",
               fg = light ? "#1B1B1B" : "#FFFFFF", dim = light ? "#8F8F8F" : "#8A8A8A", sep = light ? "#E5E5E5" : "#404040";

        string xaml = $$"""
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <Style TargetType="ContextMenu">
    <Setter Property="HasDropShadow" Value="False"/>
    <Setter Property="FontFamily" Value="Segoe UI Variable Text, Segoe UI"/>
    <Setter Property="FontSize" Value="13"/>
    <Setter Property="Foreground" Value="{{fg}}"/>
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="ContextMenu">
          <Border Margin="10" Background="{{bg}}" BorderBrush="{{border}}" BorderThickness="1" CornerRadius="12" Padding="0,6" MinWidth="220">
            <Border.Effect><DropShadowEffect BlurRadius="22" ShadowDepth="4" Opacity="0.4" Color="Black"/></Border.Effect>
            <StackPanel IsItemsHost="True" KeyboardNavigation.DirectionalNavigation="Cycle" Grid.IsSharedSizeScope="True"/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType="MenuItem">
    <Setter Property="Foreground" Value="{{fg}}"/>
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="MenuItem">
          <Border x:Name="Bd" Margin="6,1" Padding="10,8,16,8" CornerRadius="8" Background="Transparent" SnapsToDevicePixels="True">
            <Grid>
              <Grid.ColumnDefinitions>
                <ColumnDefinition Width="Auto" MinWidth="22" SharedSizeGroup="Icon"/>
                <ColumnDefinition Width="*"/>
              </Grid.ColumnDefinitions>
              <Grid Width="16" Height="16" Margin="0,0,10,0" VerticalAlignment="Center">
                <ContentPresenter ContentSource="Icon" HorizontalAlignment="Center" VerticalAlignment="Center"/>
                <TextBlock x:Name="Check" Text="&#xE73E;" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" FontSize="12" Visibility="Collapsed" HorizontalAlignment="Center" VerticalAlignment="Center"/>
              </Grid>
              <ContentPresenter Grid.Column="1" ContentSource="Header" RecognizesAccessKey="True" VerticalAlignment="Center"/>
            </Grid>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property="IsChecked" Value="True"><Setter TargetName="Check" Property="Visibility" Value="Visible"/></Trigger>
            <Trigger Property="IsHighlighted" Value="True"><Setter TargetName="Bd" Property="Background" Value="{{hover}}"/></Trigger>
            <Trigger Property="IsEnabled" Value="False"><Setter Property="Foreground" Value="{{dim}}"/></Trigger>
            <Trigger Property="FontWeight" Value="SemiBold"><Setter TargetName="Bd" Property="Padding" Value="10,8,16,2"/><Setter Property="FontSize" Value="11.5"/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key="{x:Static MenuItem.SeparatorStyleKey}" TargetType="Separator">
    <Setter Property="Template">
      <Setter.Value>
        <ControlTemplate TargetType="Separator"><Rectangle Height="1" Margin="14,5" Fill="{{sep}}"/></ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>
""";
        try
        {
            var dict = (ResourceDictionary)System.Windows.Markup.XamlReader.Parse(xaml);
            app.Resources.MergedDictionaries.Clear();
            app.Resources.MergedDictionaries.Add(dict);
        }
        catch (Exception ex) { Program.Log(ex); }
    }

    public static void Apply(Settings s)
    {
        InstallMenuStyle(s);
        try { AccentColor = (Color)ColorConverter.ConvertFromString(s.Accent); } catch { AccentColor = Colors.DodgerBlue; }
        Accent = Solid(AccentColor);
        PillBorderThickness = 1; PillCornerScale = 0.5; PillShadowOpacity = 0.32; PillShadowColor = Colors.Black;
        switch (s.Style)
        {
            case "Light":
                Fg = Solid("#1B1B22"); FgDim = Solid("#6B6B78");
                PillBg = Grad("#F2FFFFFF", "#E6F1F1F6"); PillBorder = Solid("#33000000");
                TileBg = Solid("#14000000"); PopupBg = Solid("#F6F7F7FB"); Hover = Solid("#22000000");
                break;
            case "Dark":
                Fg = Solid("#F4F4F8"); FgDim = Solid("#9A9AA8");
                PillBg = Grad("#F0242429", "#F01A1A1F"); PillBorder = Solid("#26FFFFFF");
                TileBg = Solid("#1AFFFFFF"); PopupBg = Solid("#F2202026"); Hover = Solid("#26FFFFFF");
                break;
            case "Midnight":
                Fg = Solid("#E8ECFF"); FgDim = Solid("#8E97C2");
                PillBg = Grad("#F0101530", "#F00A0D20"); PillBorder = Solid("#337C9CFF");
                TileBg = Solid("#1A7C9CFF"); PopupBg = Solid("#F2101530"); Hover = Solid("#2A7C9CFF");
                break;
            case "Aurora":
                Fg = Solid("#ECFFF8"); FgDim = Solid("#9BD8C8");
                PillBg = DiagGrad("#E00F3B3E", "#E02A1548", "#E0101C3A"); PillBorder = Solid("#664ADE9A");
                TileBg = Solid("#1E4ADE9A"); PopupBg = Solid("#F012222E"); Hover = Solid("#304ADE9A");
                break;
            case "Sunset":
                Fg = Solid("#FFF6EE"); FgDim = Solid("#F0B8A8");
                PillBg = DiagGrad("#E04A1942", "#E0893168", "#E0C85A32"); PillBorder = Solid("#66FFB84D");
                TileBg = Solid("#22FFB84D"); PopupBg = Solid("#F02E162C"); Hover = Solid("#33FFB84D");
                break;
            case "Neon":
                Fg = Solid("#F2F6FF"); FgDim = Solid("#94A3B8");
                PillBg = Grad("#EE0B0E17", "#EE181E34");
                PillBorder = Solid(Color.FromArgb(200, AccentColor.R, AccentColor.G, AccentColor.B));
                PillBorderThickness = 1.5;
                TileBg = Solid(Color.FromArgb(32, AccentColor.R, AccentColor.G, AccentColor.B));
                PopupBg = Solid("#F40D111C");
                Hover = Solid(Color.FromArgb(56, AccentColor.R, AccentColor.G, AccentColor.B));
                break;
            case "Ocean":
                Fg = Solid("#F0FAFF"); FgDim = Solid("#93C5FD");
                PillBg = DiagGrad("#E60C2D48", "#E6145374", "#E60A4A5E"); PillBorder = Solid("#5538BDF8");
                TileBg = Solid("#1E38BDF8"); PopupBg = Solid("#F00E263C"); Hover = Solid("#3038BDF8");
                break;
            case "Frosted":
                Fg = Solid("#1A202C"); FgDim = Solid("#4A5568");
                PillBg = DiagGrad("#CCFFFFFF", "#C4EBF4FF", "#B8DCE8FF"); PillBorder = Solid("#99FFFFFF");
                TileBg = Solid("#18000000"); PopupBg = Solid("#EEFFFFFF"); Hover = Solid("#28000000");
                break;
            default: // Glass
                Fg = Solid("#FFFFFFFF"); FgDim = Solid("#B8FFFFFF");
                PillBg = Grad("#8C3A3A4A", "#8C14141E"); PillBorder = Solid("#40FFFFFF");
                TileBg = Solid("#22FFFFFF"); PopupBg = Solid("#E61C1C26"); Hover = Solid("#30FFFFFF");
                break;
        }
        if (s.PopupAlpha < 100) { var b = PopupBg.CloneCurrentValue(); b.Opacity = Math.Clamp(s.PopupAlpha, 20, 100) / 100.0; b.Freeze(); PopupBg = b; }
    }

    public static Brush Solid(string hex) => Solid((Color)ColorConverter.ConvertFromString(hex));
    public static Brush Solid(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

    public static Brush Grad(string top, string bottom)
    {
        var g = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(top),
                                        (Color)ColorConverter.ConvertFromString(bottom), new Point(0.5, 0), new Point(0.5, 1));
        g.Freeze();
        return g;
    }

    private static Brush DiagGrad(string start, string mid, string end)
    {
        var g = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0), EndPoint = new Point(1, 1),
            GradientStops = new GradientStopCollection
            {
                new((Color)ColorConverter.ConvertFromString(start), 0.0),
                new((Color)ColorConverter.ConvertFromString(mid),   0.5),
                new((Color)ColorConverter.ConvertFromString(end),   1.0),
            }
        };
        g.Freeze();
        return g;
    }
}

