namespace RunWise.Services;


public static class MapTiles
{
    public const string MapTilerKey = "b1XoWAYPq9JJfoe6P1pa";   // <-- paste your MapTiler key here

    // MapTiler style id. Others: "basic-v2", "bright-v2", "outdoor-v2", "dataviz"
    private const string MapTilerStyle = "streets-v2";

    public static bool UsingMapTiler => !string.IsNullOrWhiteSpace(MapTilerKey);

    // JavaScript that adds the tile layer to a Leaflet map stored in a variable called "map"
    public static string LeafletLayerJs()
    {
        var (url, attribution, maxZoom) = UsingMapTiler
            ? ($"https://api.maptiler.com/maps/{MapTilerStyle}/256/{{z}}/{{x}}/{{y}}.png?key={MapTilerKey.Trim()}",
               "© MapTiler © OpenStreetMap contributors", 20)
            : ("https://tile.openstreetmap.org/{z}/{x}/{y}.png",
               "© OpenStreetMap contributors", 19);

        return $"L.tileLayer('{url}', {{ maxZoom: {maxZoom}, attribution: '{attribution}' }}).addTo(map);";
    }

    // CSS for the tile pane. OSM's default colours are softened to fit the app's light theme;
    // MapTiler's style already looks clean, so it's left as is.
    public static string TileCss() => UsingMapTiler
        ? ""
        : ".leaflet-tile-pane { filter: saturate(0.55) brightness(1.04) contrast(0.95); }";
}
