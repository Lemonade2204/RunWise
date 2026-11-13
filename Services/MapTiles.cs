namespace RunWise.Services;


public static class MapTiles
{
    public const string MapTilerKey = "b1XoWAYPq9JJfoe6P1pa";   

    
    private const string MapTilerStyle = "streets-v2";

    public static bool UsingMapTiler => !string.IsNullOrWhiteSpace(MapTilerKey);

    
    public static string LeafletLayerJs()
    {
        var (url, attribution, maxZoom) = UsingMapTiler
            ? ($"https://api.maptiler.com/maps/{MapTilerStyle}/256/{{z}}/{{x}}/{{y}}.png?key={MapTilerKey.Trim()}",
               "© MapTiler © OpenStreetMap contributors", 20)
            : ("https://tile.openstreetmap.org/{z}/{x}/{y}.png",
               "© OpenStreetMap contributors", 19);

        return $"L.tileLayer('{url}', {{ maxZoom: {maxZoom}, attribution: '{attribution}' }}).addTo(map);";
    }

    // One tile for drawing outside the WebView (share card); MapTiler's is the sharp @2x version
    public static string TileUrl(int z, int x, int y) => UsingMapTiler
        ? $"https://api.maptiler.com/maps/{MapTilerStyle}/256/{z}/{x}/{y}@2x.png?key={MapTilerKey.Trim()}"
        : $"https://tile.openstreetmap.org/{z}/{x}/{y}.png";

    public static string TileCss() => UsingMapTiler
        ? ""
        : ".leaflet-tile-pane { filter: saturate(0.55) brightness(1.04) contrast(0.95); }";
}
