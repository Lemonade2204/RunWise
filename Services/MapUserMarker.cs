namespace RunWise.Services;

// The "you are here" marker shared by the Map and Run pages: a blue dot with a soft pulse and a
// direction cone that turns with the runner (setHeading). Leaflet must be loaded, and the page's
// marker must be in a variable called "marker" created with icon: meIcon().
public static class MapUserMarker
{
    public static string Css() => """
        .me { position: relative; width: 22px; height: 22px; }
        .me-dot {
            position: absolute; inset: 3px; border-radius: 50%;
            background: #4A6CF7; border: 3px solid #fff;
            box-shadow: 0 2px 6px rgba(27,34,55,0.35);
        }
        .me-pulse {
            position: absolute; inset: -8px; border-radius: 50%;
            background: rgba(74,108,247,0.30);
            animation: me-pulse 2s ease-out infinite;
        }
        @keyframes me-pulse {
            0%   { transform: scale(0.4); opacity: 0.9; }
            100% { transform: scale(1.6); opacity: 0; }
        }
        /* Direction cone: an 80x80 box centred on the dot, rotated around its centre */
        .me-cone {
            position: absolute; left: -29px; top: -29px; width: 80px; height: 80px;
            display: none; pointer-events: none;
            transition: transform 0.25s linear;
        }
        """;

    public static string Js() => """
        function meIcon() {
            return L.divIcon({
                className: '',
                html: "<div class='me'>" +
                      "<div class='me-cone'><svg width='80' height='80' viewBox='0 0 80 80'>" +
                      "<defs><radialGradient id='meCone' cx='40' cy='40' r='40' gradientUnits='userSpaceOnUse'>" +
                      "<stop offset='0' stop-color='#4A6CF7' stop-opacity='0.6'/>" +
                      "<stop offset='1' stop-color='#4A6CF7' stop-opacity='0'/>" +
                      "</radialGradient></defs>" +
                      "<path d='M40 40 L22 4 A40 40 0 0 1 58 4 Z' fill='url(#meCone)'/></svg></div>" +
                      "<div class='me-pulse'></div><div class='me-dot'></div></div>",
                iconSize: [22, 22],
                iconAnchor: [11, 11]
            });
        }

        // Degrees clockwise from north. Turns the short way round (350 -> 10 goes +20, not -340).
        var meRotation = null;
        window.setHeading = function (deg) {
            if (typeof marker === 'undefined' || !marker) return;
            var el = marker.getElement();
            var cone = el && el.querySelector('.me-cone');
            if (!cone) return;
            if (meRotation === null) meRotation = deg;
            else meRotation += ((deg - meRotation) % 360 + 540) % 360 - 180;
            cone.style.transform = 'rotate(' + meRotation + 'deg)';
            cone.style.display = 'block';
        };
        """;
}
