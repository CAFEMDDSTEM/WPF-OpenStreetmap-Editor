using MahApps.Metro.IconPacks;
using WPF_OpenStreetmap_Editor.Services;

namespace WPF_OpenStreetmap_Editor.Tests.Services;

public class PresetIconCatalogTests {
    [Theory]
    [InlineData("presets/sport/soccer.svg", "Sports", "Trophy")]
    [InlineData("presets/sport/stadium.svg", "Stadium", "Trophy")]
    [InlineData("presets/landmark/works.svg", "Man Made", "Factory")]
    [InlineData("presets/landmark/windmill.svg", "Windmill", "Wind")]
    [InlineData("presets/landmark/lighthouse.svg", "Lighthouse", "Lamp")]
    [InlineData("presets/tower/water_tower.svg", "Water Tower", "TowerControl")]
    [InlineData("presets/leisure/playground.svg", "Playground", "Play")]
    [InlineData("presets/emergency/fire_station.svg", "Fire Station", "Siren")]
    [InlineData("presets/power/power.svg", "Power", "Zap")]
    [InlineData("presets/transport/way/way_primary.svg", "Primary", "Route")]
    [InlineData("presets/nautical/ferry.svg", "Ferry Terminal", "Ship")]
    [InlineData("presets/transport/railway/rail.svg", "Transport", "TrainFront")]
    public void Resolve_MapsPresetIconAndCategoryToSpecificLucideIcon(string icon, string name, string expectedKind) {
        var result = PresetIconCatalog.Resolve(icon, name);

        Assert.Equal(expectedKind, result);
        Assert.True(Enum.TryParse<PackIconLucideKind>(result, ignoreCase: true, out _));
    }
}
