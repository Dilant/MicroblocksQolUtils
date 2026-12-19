using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System.Runtime.CompilerServices;

namespace Celeste.Mod.MicroblocksQolUtils;

public static partial class MiniMapRenderer {
    private const float ScreenWidth = 1920f;
    private const float Margin = 22f;
    private static readonly ConditionalWeakTable<SolidTiles, SolidRunCache> SolidRuns = new();
    private static readonly ConditionalWeakTable<Level, MapFocusState> MapFocusStates = new();
    private static Texture2D? solidPixel;

    public static void Dispose() {
        solidPixel?.Dispose();
        solidPixel = null;
    }

    public static float Render(Level level) {
        QolSettings settings = MicroblocksQolUtilsModule.Settings;
        if (!settings.MiniMapEnabled) return 0f;
        Player? player = level.Tracker.GetEntity<Player>();
        SolidTiles? solids = level.Tracker.GetEntity<SolidTiles>();
        if (solids is null || !TryResolvePlayerCenter(level, player, out Vector2 playerCenter)) return 0f;

        float size = settings.MiniMapSize;
        float radius = size / 2f;
        Vector2 center = new(ScreenWidth - Margin - radius, Margin + radius);
        float pixelsPerWorld = ResolveScale(level, size, settings.MiniMapZoom);
        Color levelBackground = level.BackgroundColor;
        MaterialPalette palette = MaterialPalette.FromSeed(
            settings.MiniMapAdaptiveColors
                ? levelBackground
                : AreaData.Get(level.Session.Area)?.TitleBaseColor ?? new Color(126, 99, 184)
        );
        Color background = palette.SurfaceHigh * (settings.MiniMapBackgroundOpacity / 10f);
        if (settings.MiniMapBackground) {
            if (settings.MiniMapShape == MiniMapShape.Circle) MaterialUi.Circle(center, radius, background);
            else MaterialUi.RoundedRect(center.X - radius, center.Y - radius, size, size, 24f, background);
        }

        Color mapBackdrop = settings.MiniMapBackground
            ? CompositeOver(background, levelBackground)
            : levelBackground;
        Color terrainColor = settings.MiniMapAdaptiveColors
            ? AdaptiveForeground(mapBackdrop) * 0.9f
            : Color.SlateGray * 0.9f;
        if (settings.MiniMapRoomBackgrounds && settings.MiniMapRoomBackgroundOpacity > 0)
            DrawRoomBackgrounds(level, playerCenter, center, radius, pixelsPerWorld, settings.MiniMapShape,
                settings.MiniMapRoomBackgroundOpacity / 10f);
        if (settings.MiniMapRoomBounds) {
            IReadOnlySet<string>? route = settings.MiniMapHighlightRoute
                ? RoomRouteCache.RouteToGoal(level)
                : null;
            DrawRoomBounds(level, playerCenter, center, radius, pixelsPerWorld, settings.MiniMapShape,
                terrainColor * 0.52f, palette.Primary * 0.9f, new Color(255, 190, 64) * 0.95f, route);
        }
        DrawSolids(solids, playerCenter, center, radius, pixelsPerWorld, settings.MiniMapShape, terrainColor);
        if (settings.MiniMapCollectibles && level.Session.MapData is MapData map)
            DrawCollectibles(map, level, playerCenter, center, radius, pixelsPerWorld, settings);
        foreach (RemotePlayer remote in MiaoNetBridge.Players) {
            if (!settings.ShowMiaoNetPlayers) break;
            DrawRemote(remote, playerCenter, center, radius, pixelsPerWorld, settings);
        }
        DrawLocalPlayer(center, settings.MiniMapAvatarShape);

        Color border = settings.MiniMapAdaptiveColors
            ? AdaptiveForeground(mapBackdrop) * 0.8f
            : palette.Outline;
        if (settings.MiniMapBorder) {
            if (settings.MiniMapShape == MiniMapShape.Circle) MaterialUi.CircleOutline(center, radius, 2f, border);
            else MaterialUi.RoundedOutline(center.X - radius, center.Y - radius, size, size, 24f, 2f, border);
        }

        List<string> data = [];
        if (settings.ShowRoomsRemaining) {
            int? rooms = RoomRouteCache.RoomsToGoal(level);
            data.Add(rooms is int count ? $"还剩 {count} 面" : "还剩 ? 面");
        }
        if (settings.ShowMapPlayerCount) data.Add($"{MiaoNetBridge.PlayersInMap} 人");
        if (settings.ShowClock) data.Add(DateTime.Now.ToString("HH:mm:ss"));
        float reservedBottom = Margin + size;
        if (data.Count > 0) {
            string text = string.Join("  ·  ", data);
            Vector2 textPosition = center + new Vector2(0f, radius + 10f);
            const float preferredScale = 0.42f;
            float availableWidth = Math.Max(1f, size - 24f);
            Vector2 preferredSize = SystemTtfFont.Measure(text, preferredScale);
            float scale = preferredSize.X <= availableWidth
                ? preferredScale
                : preferredScale * availableWidth / preferredSize.X;
            Vector2 measured = SystemTtfFont.Measure(text, scale);
            if (settings.HudMaterialSurfaces) {
                MaterialUi.AcrylicSurface(
                    textPosition.X - measured.X / 2f - 12f,
                    textPosition.Y - 5f,
                    measured.X + 24f,
                    measured.Y + 10f,
                    14f,
                    palette.SurfaceHigh * 0.92f,
                    palette.Outline
                );
            }
            SystemTtfFont.Draw(
                text,
                textPosition,
                new Vector2(0.5f, 0f),
                scale,
                palette.OnSurface,
                settings.HudMaterialSurfaces ? 0f : 1f,
                Color.Black
            );
            reservedBottom = textPosition.Y + measured.Y + 5f;
        }
        return reservedBottom;
    }

    private static bool TryResolvePlayerCenter(Level level, Player? player, out Vector2 center) {
        MapFocusState state = MapFocusStates.GetValue(level, static _ => new MapFocusState());
        if (player is not null) {
            center = player.Center;
            state.LastPlayerCenter = center;
            state.HasPlayerCenter = true;
            return true;
        }

        PlayerDeadBody? deadBody = PlayerLifecycle.Latest.DeadBody;
        if (deadBody is null) {
            center = default;
            return false;
        }

        // Player.Die removes the Player immediately and replaces it with a body for the
        // animation. Keep using the exact collider center captured on the preceding frame;
        // Position is only a fallback for a death before this HUD has rendered once.
        center = state.HasPlayerCenter ? state.LastPlayerCenter : deadBody.Position;
        return true;
    }

    private static float ResolveScale(Level level, float size, int zoom) {
        if (zoom > 0) return 0.24f * zoom;
        Rectangle room = level.Bounds;
        float largestDimension = Math.Max(1f, Math.Max(room.Width, room.Height));
        return Math.Max(0.02f, (size - 28f) / largestDimension);
    }

    private sealed class MapFocusState {
        public Vector2 LastPlayerCenter;
        public bool HasPlayerCenter;
    }
}
