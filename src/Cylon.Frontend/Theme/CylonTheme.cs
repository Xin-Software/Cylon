using MudBlazor;

namespace Cylon.Frontend.Theme;

public static class CylonTheme
{
    public static MudTheme Dark { get; } = new()
    {
        PaletteDark = new PaletteDark
        {
            Primary = "#C93238",
            PrimaryLighten = "#E1494F",
            Background = "#0B0E11",
            BackgroundGray = "#111519",
            Surface = "#171C21",
            AppbarBackground = "#111519",
            DrawerBackground = "#111519",
            DrawerText = "#E7E9EB",
            DrawerIcon = "#929CA6",
            TextPrimary = "#E7E9EB",
            TextSecondary = "#929CA6",
            ActionDefault = "#E7E9EB",
            Divider = "#39424A",
            LinesDefault = "#39424A",
            Success = "#438B75",
            Warning = "#D49B52",
            Info = "#648DA8"
        },
        Typography = new Typography
        {
            Default = new DefaultTypography { FontFamily = ["Inter", "sans-serif"] },
            H1 = new H1Typography { FontFamily = ["Chakra Petch", "sans-serif"], FontWeight = "700" },
            H2 = new H2Typography { FontFamily = ["Chakra Petch", "sans-serif"], FontWeight = "700" },
            H3 = new H3Typography { FontFamily = ["Chakra Petch", "sans-serif"], FontWeight = "600" },
            H4 = new H4Typography { FontFamily = ["Chakra Petch", "sans-serif"], FontWeight = "600" },
            H5 = new H5Typography { FontFamily = ["Chakra Petch", "sans-serif"], FontWeight = "600" },
            H6 = new H6Typography { FontFamily = ["Chakra Petch", "sans-serif"], FontWeight = "600" },
            Button = new ButtonTypography { FontFamily = ["Chakra Petch", "sans-serif"], FontWeight = "600" }
        }
    };
}
