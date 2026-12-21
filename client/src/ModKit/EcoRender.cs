using System;

namespace ModKit
{
    public enum EcoMode
    {
        Full = 0,     // Hiển thị đầy đủ bình thường
        Lite = 1,     // Tắt âm thanh + tắt hiệu ứng skill thừa + lowGraphic
        Grid = 2,     // Treo lưới nhiều cửa sổ: ẩn nhân vật/quái/NPC phụ, giữ map & HUD nhẹ
        Blackout = 3, // Phủ màn đen chỉ vẽ HUD trạng thái (tối ưu CPU thấp nhất khi mở cửa sổ)
        MapOnly = 4   // Siêu tối giản: nền trơn + khung gạch địa hình 24x24 + cổng, bỏ ảnh nền/tile/cây/hiệu ứng/bóng, giữ sprite thực thể + HUD
    }

    /// <summary>
    /// Chính sách hiển thị & âm thanh tập trung cho chạy đa tab VPS.
    /// Mọi điểm vẽ trong Game/ chỉ cần hỏi lớp này thay vì rải nhiều cờ rời.
    /// </summary>
    public static class EcoRender
    {
        public static volatile EcoMode Mode = EcoMode.Full;
        public static volatile bool MuteAudio = false;
        public static volatile bool MaskCredentials = false;
        public static volatile bool HideWorldChat = true;

        public static bool IsBlackout => Mode == EcoMode.Blackout;
        public static bool IsMapOnly => Mode == EcoMode.MapOnly;
        public static bool DrawMapArt => Mode != EcoMode.MapOnly && Mode != EcoMode.Blackout;
        public static bool DrawAmbientEffects => Mode == EcoMode.Full || Mode == EcoMode.Lite;
        public static bool DrawSkillEffects => Mode == EcoMode.Full;
        public static bool DrawOtherCharacters => Mode == EcoMode.Full || Mode == EcoMode.Lite || Mode == EcoMode.MapOnly;
        public static bool DrawMobs => Mode == EcoMode.Full || Mode == EcoMode.Lite || Mode == EcoMode.MapOnly;
        public static bool DrawNpcs => Mode == EcoMode.Full || Mode == EcoMode.Lite || Mode == EcoMode.MapOnly;
        public static bool AllowAudio => !MuteAudio && Mode == EcoMode.Full;

        public static void Apply(EcoMode mode)
        {
            EcoMode prev = Mode;
            Mode = mode;
            MuteAudio = mode != EcoMode.Full;
            if (mode == EcoMode.Full)
            {
                ModConfig.LowGraphic = false;
                GameCanvas.lowGraphic = false;
            }
            else
            {
                ModConfig.LowGraphic = true;
                GameCanvas.lowGraphic = true;
                try { Sound.stopAllz(); } catch { }
            }
            bool leftHiddenArt = prev == EcoMode.MapOnly || prev == EcoMode.Blackout;
            if (DrawMapArt && (leftHiddenArt || (mode == EcoMode.Full && GameCanvas.imgBG == null)))
            {
                // Khôi phục ảnh nền & tile map ngay cả khi chuyển vòng MapOnly -> Blackout -> Full
                try
                {
                    TileMap.lastBgID = -1;
                    TileMap.lastType = -1;
                    GameCanvas.imgBG = null;
                    if (PresentationState.Active && GameCanvas.currentScreen == GameScr.instance && TileMap.mapID >= 0)
                    {
                        TileMap.loadTileImage();
                        TileMap.loadMainTile();
                        if (TileMap.bgID >= 0) GameCanvas.loadBG(TileMap.bgID);
                    }
                }
                catch { }
            }
        }

        public static EcoMode Parse(string raw, EcoMode fallback = EcoMode.Full)
        {
            if (string.IsNullOrWhiteSpace(raw)) return fallback;
            switch (raw.Trim().ToLowerInvariant())
            {
                case "0": case "full": case "normal": return EcoMode.Full;
                case "1": case "lite": case "low": return EcoMode.Lite;
                case "2": case "grid": case "eco": return EcoMode.Grid;
                case "3": case "blackout": case "black": case "headless": return EcoMode.Blackout;
                case "4": case "map": case "maponly": case "map_only": case "wireframe": case "minimal": return EcoMode.MapOnly;
                default: return fallback;
            }
        }

        public static bool TryPaintBlackout(mGraphics g)
        {
            if (Mode != EcoMode.Blackout || g == null) return false;
            g.setColor(0x10141C);
            g.fillRect(0, 0, GameCanvas.w, GameCanvas.h);
            return true;
        }

        public static bool TryPaintMapOnlySky(mGraphics g)
        {
            if (Mode != EcoMode.MapOnly || g == null) return false;
            g.translate(-g.getTranslateX(), -g.getTranslateY());
            g.setColor(0x0F1724);
            g.fillRect(0, 0, GameCanvas.w, GameCanvas.h);
            return true;
        }

        public static bool TryPaintMapOnlyTiles(mGraphics g)
        {
            if (Mode != EcoMode.MapOnly || g == null) return false;
            if (Char.isLoadingMap) return true;
            int[] maps = TileMap.maps;
            int[] types = TileMap.types;
            int tmw = TileMap.tmw;
            int tmh = TileMap.tmh;
            int sz = TileMap.size > 0 ? TileMap.size : 24;
            if (maps == null || types == null || tmw <= 0 || tmh <= 0) return true;

            int x0 = System.Math.Max(0, GameScr.gssx);
            int x1 = System.Math.Min(tmw, GameScr.gssxe);
            int y0 = System.Math.Max(0, GameScr.gssy);
            int y1 = System.Math.Min(tmh, GameScr.gssye);

            const int surfaceMask = TileMap.T_TOP | TileMap.T_BRIDGE;
            const int wallMask = TileMap.T_LEFT | TileMap.T_RIGHT | TileMap.T_BOTTOM | TileMap.T_SOLIDGROUND;

            for (int x = x0; x < x1; x++)
            {
                for (int y = y0; y < y1; y++)
                {
                    int idx = y * tmw + x;
                    if ((uint)idx >= (uint)maps.Length || (uint)idx >= (uint)types.Length) continue;
                    int tile = maps[idx];
                    int tt = types[idx];
                    if (tile == 0 && (tt & (surfaceMask | wallMask)) == 0) continue;
                    if ((tt & TileMap.T_OUTSIDE) != 0) continue;

                    int px = x * sz;
                    int py = y * sz;
                    if ((tt & surfaceMask) != 0)
                    {
                        g.setColor(0x1B293B);
                        g.fillRect(px, py, sz, sz);
                        g.setColor(0x2DD4BF);
                        g.fillRect(px, py, sz, 2);
                        g.setColor(0x283C52);
                        g.drawRect(px, py, sz, sz);
                    }
                    else
                    {
                        bool exposed = (tt & wallMask) != 0
                            || y == 0 || maps[(y - 1) * tmw + x] == 0
                            || x == 0 || maps[idx - 1] == 0
                            || x == tmw - 1 || maps[idx + 1] == 0
                            || (y > 0 && (types[(y - 1) * tmw + x] & surfaceMask) != 0);
                        if (!exposed) continue;
                        g.setColor(0x24364B);
                        g.drawRect(px, py, sz, sz);
                    }
                }
            }

            if (TileMap.vGo != null)
            {
                for (int i = 0; i < TileMap.vGo.size(); i++)
                {
                    if (TileMap.vGo.elementAt(i) is not Waypoint wp) continue;
                    int wx = wp.minX;
                    int wy = wp.minY;
                    int ww = System.Math.Max(14, wp.maxX - wp.minX);
                    int wh = System.Math.Max(24, wp.maxY - wp.minY);
                    g.setColor(0x0E3A2F, 0.78f);
                    g.fillRect(wx, wy, ww, wh);
                    g.setColor(0x10B981);
                    g.drawRect(wx, wy, ww, wh);
                }
            }
            return true;
        }
    }
}
