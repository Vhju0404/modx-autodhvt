using System;
using System.Globalization;

namespace ModKit
{
    public enum HudTier
    {
        Micro = 0,   // Cửa sổ siêu nhỏ (<235px, vd 160x110, 220x150)
        Compact = 1, // Cửa sổ gọn (235..449px, vd 300x195, 380x240)
        Wide = 2     // Cửa sổ rộng (>=450px, vd 500x320, 720x450, 1024x600)
    }

    public readonly struct HudLayout
    {
        public readonly HudTier Tier;
        public readonly int X, Y, W, H;
        public HudLayout(HudTier tier, int x, int y, int w, int h)
        {
            Tier = tier; X = x; Y = y; W = w; H = h;
        }
    }

    /// <summary>
    /// HUD nổi đáp ứng linh hoạt theo kích thước cửa sổ thực (Micro / Compact / Wide / Blackout).
    /// Đặt gọn góc trên-phải (vùng trống sau khi ẩn Chat Thế Giới), không che thanh máu, icon buff, nhân vật hay nút R.
    /// </summary>
    public static class ModHudRenderer
    {
        private static string ResolvePillText()
        {
            if (!string.IsNullOrWhiteSpace(ModHost.HudPillText))
                return ModHost.HudPillText.Trim();
            return EcoRender.Mode == EcoMode.Full ? "FULL" : "ECO";
        }

        public static HudLayout ComputeLayout(int canvasW, int canvasH, int winW, int winH, bool blackout)
            => ComputeLayout(canvasW, canvasH, winW, winH, blackout, EcoRender.HideWorldChat);

        public static HudLayout ComputeLayout(int canvasW, int canvasH, int winW, int winH, bool blackout, bool hideWorldChat)
        {
            int cw = System.Math.Max(160, canvasW);
            int ch = System.Math.Max(100, canvasH);
            int effW = winW > 0 ? winW : cw;

            if (blackout)
            {
                int bw = System.Math.Clamp(cw - 24, 156, 286);
                int bh = effW < 235 ? 56 : 66;
                return new HudLayout(effW < 235 ? HudTier.Micro : (effW < 450 ? HudTier.Compact : HudTier.Wide),
                    (cw - bw) / 2, System.Math.Max(6, (ch - bh) / 2), bw, bh);
            }

            // Góc trên-trái: khung HP/MP gốc chiếm x = 0..141, y = 0..37.
            // Góc trên-phải: khi ẩn Chat Thế Giới (info2 + nút R), bám sát mép phải cw-3; khi bật lại, chừa 42px cho nút R.
            int rightEdge = hideWorldChat ? (cw - 3) : (cw - 42);
            int leftMin = 145;
            int avail = rightEdge - leftMin;

            if (effW < 235)
            {
                int w = System.Math.Clamp(avail, 114, 156);
                int x = System.Math.Max(2, rightEdge - w);
                return new HudLayout(HudTier.Micro, x, 2, w, 38);
            }
            if (effW < 450 || cw < 450)
            {
                int w = System.Math.Clamp(avail, 124, 228);
                int x = System.Math.Max(2, rightEdge - w);
                return new HudLayout(HudTier.Compact, x, 2, w, 50);
            }
            else
            {
                int w = System.Math.Clamp(cw - 190, 240, 320);
                int x = System.Math.Max(leftMin, rightEdge - w);
                return new HudLayout(HudTier.Wide, x, 3, w, 58);
            }
        }

        public static void Draw(mGraphics g, int measuredFps)
        {
            if (g == null) return;
            if (GameCanvas.currentDialog != null ||
                (GameCanvas.menu != null && GameCanvas.menu.showMenu) ||
                (GameCanvas.panel != null && GameCanvas.panel.isShow))
                return;

            Char me = Char.myCharz();
            bool inGame = GameCanvas.currentScreen == GameScr.instance && me != null && !string.IsNullOrEmpty(me.cName);
            if (!inGame) return;

            g.translate(-g.getTranslateX(), -g.getTranslateY());
            g.setClip(0, 0, GameCanvas.w, GameCanvas.h);

            int winW = ModHost.Host?.ClientWidth ?? GameCanvas.w;
            int winH = ModHost.Host?.ClientHeight ?? GameCanvas.h;
            bool blackout = EcoRender.IsBlackout;
            HudLayout lay = ComputeLayout(GameCanvas.w, GameCanvas.h, winW, winH, blackout);

            int fps = measuredFps > 0 ? measuredFps : ModConfig.TargetFps;
            string pill = ResolvePillText();
            string status = CleanStatus(ModHost.HudStatus);
            int accent = PickAccentColor(status, me);

            if (blackout)
            {
                DrawBlackoutCard(g, lay, me, pill, fps, status, accent);
                return;
            }
            if (lay.Tier == HudTier.Micro) DrawMicroCard(g, lay, me, pill, status, accent);
            else if (lay.Tier == HudTier.Compact) DrawCompactCard(g, lay, me, pill, fps, status, accent);
            else DrawWideCard(g, lay, me, pill, fps, status, accent);
        }

        private static void DrawCardFrame(mGraphics g, HudLayout lay, int accent, int headerH, bool opaque = false)
        {
            if (opaque)
            {
                g.setColor(0x0B1424);
                g.fillRect(lay.X, lay.Y, lay.W, lay.H);
            }
            else
            {
                g.setColor(0x09111E, 0.91f);
                g.fillRect(lay.X, lay.Y, lay.W, lay.H);
            }
            if (headerH > 0)
            {
                if (opaque) g.setColor(0x13243B);
                else g.setColor(0x13243B, 0.96f);
                g.fillRect(lay.X + 1, lay.Y + 1, lay.W - 2, headerH);
                g.setColor(0x1F3654);
                g.fillRect(lay.X + 3, lay.Y + headerH + 1, lay.W - 4, 1);
            }
            g.setColor(0x2D4A6E);
            g.drawRect(lay.X, lay.Y, lay.W - 1, lay.H - 1);
            // Dải màu trạng thái sắc nét cạnh trái
            g.setColor(accent);
            g.fillRect(lay.X, lay.Y, 3, lay.H);
        }

        private static void DrawMicroCard(mGraphics g, HudLayout lay, Char me, string pill, string status, int accent)
        {
            DrawCardFrame(g, lay, accent, 13);
            int lx = lay.X + 6;
            int rx = lay.X + lay.W - 4;
            int innerW = lay.W - 10;

            string loc = $"M{TileMap.mapID} K{TileMap.zoneID}";
            DrawText(g, mFont.tahoma_7b_yellow, loc, lx, lay.Y + 2, mFont.LEFT);
            if (!string.IsNullOrEmpty(pill) && lay.W >= 140)
                DrawPillRight(g, mFont.tahoma_7b_white, pill, rx, lay.Y + 2, 0x0F4C3A, 0x10B981);
            else
                DrawText(g, mFont.tahoma_7b_white, FormatCompact(me.cPower), rx, lay.Y + 2, mFont.RIGHT);

            DrawDualBars(g, lx, lay.Y + 17, innerW, 4, me);
            DrawStatusLine(g, lx, lay.Y + 25, innerW, status, accent);
        }

        private static void DrawCompactCard(mGraphics g, HudLayout lay, Char me, string pill, int fps, string status, int accent)
        {
            DrawCardFrame(g, lay, accent, 13);
            int lx = lay.X + 6;
            int rx = lay.X + lay.W - 4;
            int innerW = lay.W - 10;

            string fpsTag = lay.W >= 180 ? $"{fps}FPS" : $"{fps}F";
            int fpsW = (mFont.tahoma_7_blue1?.getWidth(fpsTag) ?? 20) + 6;
            string dispName = EcoRender.MaskCredentials ? "Acc ***" : me.cName;
            string headRaw = lay.W >= 148 ? $"{dispName} - M{TileMap.mapID} K{TileMap.zoneID}" : $"M{TileMap.mapID} K{TileMap.zoneID}";
            DrawText(g, mFont.tahoma_7b_yellow, Truncate(mFont.tahoma_7b_yellow, headRaw, innerW - fpsW), lx, lay.Y + 2, mFont.LEFT);
            DrawText(g, mFont.tahoma_7_blue1, fpsTag, rx, lay.Y + 2, mFont.RIGHT);

            bool hasCustom = !string.IsNullOrEmpty(ModHost.HudPillText);
            mFont pillFont = hasCustom ? mFont.tahoma_7b_white : mFont.tahoma_7_white;
            int pillFill = hasCustom ? 0x0F4C3A : 0x1B2B44;
            int pillEdge = hasCustom ? 0x10B981 : 0x3B577A;
            int pillW = DrawPillRight(g, pillFont, pill, rx, lay.Y + 17, pillFill, pillEdge);

            int smMaxW = innerW - pillW - 4;
            string smFull = "SM " + FormatCompact(me.cPower);
            string smShow = (mFont.tahoma_7b_white?.getWidth(smFull) ?? 54) <= smMaxW
                ? smFull
                : Truncate(mFont.tahoma_7b_white, FormatCompact(me.cPower), smMaxW);
            DrawText(g, mFont.tahoma_7b_white, smShow, lx, lay.Y + 17, mFont.LEFT);

            DrawDualBars(g, lx, lay.Y + 30, innerW, 4, me);
            DrawStatusLine(g, lx, lay.Y + 37, innerW, status, accent);
        }

        private static void DrawWideCard(mGraphics g, HudLayout lay, Char me, string pill, int fps, string status, int accent)
        {
            DrawCardFrame(g, lay, accent, 14);
            int lx = lay.X + 7;
            int rx = lay.X + lay.W - 5;
            int innerW = lay.W - 12;

            string spd = ModConfig.GameSpeed.ToString("0.#", CultureInfo.InvariantCulture);
            string fpsTag = $"x{spd} {fps}FPS";
            int fpsW = (mFont.tahoma_7_blue1?.getWidth(fpsTag) ?? 38) + 6;
            string mapName = string.IsNullOrEmpty(TileMap.mapName) ? $"M{TileMap.mapID}" : TileMap.mapName;
            string dispName = EcoRender.MaskCredentials ? "Acc ***" : me.cName;
            string head = Truncate(mFont.tahoma_7b_yellow, $"{dispName} - {mapName} [{TileMap.mapID}] K{TileMap.zoneID}", innerW - fpsW);
            DrawText(g, mFont.tahoma_7b_yellow, head, lx, lay.Y + 2, mFont.LEFT);
            DrawText(g, mFont.tahoma_7_blue1, fpsTag, rx, lay.Y + 2, mFont.RIGHT);

            string smStr = $"SM {FormatCompact(me.cPower)}";
            string posStr = $"({me.cx},{me.cy})";
            DrawText(g, mFont.tahoma_7b_white, smStr, lx, lay.Y + 18, mFont.LEFT);
            int smW = (mFont.tahoma_7b_white?.getWidth(smStr) ?? 56) + 8;
            bool hasCustom = !string.IsNullOrEmpty(ModHost.HudPillText);
            DrawPillLeft(g, hasCustom ? mFont.tahoma_7b_white : mFont.tahoma_7_white, pill, lx + smW, lay.Y + 18,
                hasCustom ? 0x0F4C3A : 0x1B2B44, hasCustom ? 0x10B981 : 0x3B577A);
            DrawText(g, mFont.tahoma_7_white, posStr, rx, lay.Y + 18, mFont.RIGHT);

            DrawDualBars(g, lx, lay.Y + 31, innerW, 4, me);
            int half = (innerW - 6) / 2;
            DrawText(g, mFont.tahoma_7_white, Truncate(mFont.tahoma_7_white, $"HP {FormatCompact(me.cHP)}/{FormatCompact(me.cHPFull)}", half), lx, lay.Y + 37, mFont.LEFT);
            DrawText(g, mFont.tahoma_7_blue1, Truncate(mFont.tahoma_7_blue1, $"KI {FormatCompact(me.cMP)}/{FormatCompact(me.cMPFull)}", half), lx + half + 6, lay.Y + 37, mFont.LEFT);

            DrawStatusLine(g, lx, lay.Y + 47, innerW, status, accent);
        }

        private static void DrawBlackoutCard(mGraphics g, HudLayout lay, Char me, string pill, int fps, string status, int accent)
        {
            DrawCardFrame(g, lay, accent, 14, opaque: true);
            int lx = lay.X + 7;
            int rx = lay.X + lay.W - 5;
            int innerW = lay.W - 12;

            string dispName = EcoRender.MaskCredentials ? "Acc ***" : me.cName;
            DrawText(g, mFont.tahoma_7b_yellow, Truncate(mFont.tahoma_7b_yellow, $"{dispName} - M{TileMap.mapID} K{TileMap.zoneID}", innerW - 40), lx, lay.Y + 3, mFont.LEFT);
            DrawText(g, mFont.tahoma_7_blue1, $"{fps}FPS", rx, lay.Y + 3, mFont.RIGHT);

            bool hasCustom = !string.IsNullOrEmpty(ModHost.HudPillText);
            int pillW = DrawPillRight(g, hasCustom ? mFont.tahoma_7b_white : mFont.tahoma_7_white, pill, rx, lay.Y + 19,
                hasCustom ? 0x0F4C3A : 0x1B2B44, hasCustom ? 0x10B981 : 0x3B577A);
            DrawText(g, mFont.tahoma_7b_white, Truncate(mFont.tahoma_7b_white, $"SM {FormatCompact(me.cPower)}", innerW - pillW - 4), lx, lay.Y + 19, mFont.LEFT);

            DrawDualBars(g, lx, lay.Y + 33, innerW, 5, me);
            if (lay.H >= 64)
            {
                int half = (innerW - 6) / 2;
                DrawText(g, mFont.tahoma_7_white, Truncate(mFont.tahoma_7_white, $"HP {FormatCompact(me.cHP)}/{FormatCompact(me.cHPFull)}", half), lx, lay.Y + 41, mFont.LEFT);
                DrawText(g, mFont.tahoma_7_blue1, Truncate(mFont.tahoma_7_blue1, $"KI {FormatCompact(me.cMP)}/{FormatCompact(me.cMPFull)}", half), lx + half + 6, lay.Y + 41, mFont.LEFT);
                DrawStatusLine(g, lx, lay.Y + 53, innerW, status, accent);
            }
            else
            {
                DrawStatusLine(g, lx, lay.Y + 42, innerW, status, accent);
            }
        }

        private static void DrawStatusLine(mGraphics g, int x, int y, int maxW, string status, int accent)
        {
            g.setColor(accent);
            g.fillRect(x, y + 3, 4, 4);
            mFont stFont = PickStatusFont(status);
            DrawText(g, stFont, Truncate(stFont, status, maxW - 7), x + 7, y, mFont.LEFT);
        }

        private static int DrawPillRight(mGraphics g, mFont font, string text, int rx, int y, int fillColor, int borderColor)
        {
            mFont f = font ?? mFont.tahoma_7b_white;
            int tw = f?.getWidth(text) ?? (text.Length * 5);
            int padX = 4;
            int pw = tw + padX * 2;
            int px = rx - pw;
            g.setColor(fillColor);
            g.fillRect(px, y - 1, pw, 11);
            g.setColor(borderColor);
            g.drawRect(px, y - 1, pw - 1, 10);
            DrawText(g, f, text, px + padX, y, mFont.LEFT);
            return pw;
        }

        private static int DrawPillLeft(mGraphics g, mFont font, string text, int lx, int y, int fillColor, int borderColor)
        {
            mFont f = font ?? mFont.tahoma_7b_white;
            int tw = f?.getWidth(text) ?? (text.Length * 5);
            int padX = 4;
            int pw = tw + padX * 2;
            g.setColor(fillColor);
            g.fillRect(lx, y - 1, pw, 11);
            g.setColor(borderColor);
            g.drawRect(lx, y - 1, pw - 1, 10);
            DrawText(g, f, text, lx + padX, y, mFont.LEFT);
            return pw;
        }

        private static void DrawDualBars(mGraphics g, int x, int y, int w, int h, Char me)
        {
            int gap = 6;
            int bw = System.Math.Max(16, (w - gap) / 2);
            double hpFrac = me.cHPFull > 0 ? System.Math.Clamp((double)me.cHP / me.cHPFull, 0.0, 1.0) : 0.0;
            double mpFrac = me.cMPFull > 0 ? System.Math.Clamp((double)me.cMP / me.cMPFull, 0.0, 1.0) : 0.0;

            g.setColor(0x1A2B42);
            g.fillRect(x, y, bw, h);
            g.fillRect(x + bw + gap, y, bw, h);

            int hpColor = hpFrac > 0.5 ? 0x22C55E : (hpFrac > 0.25 ? 0xF59E0B : 0xEF4444);
            int hpW = (int)System.Math.Round(bw * hpFrac);
            if (hpW > 0) { g.setColor(hpColor); g.fillRect(x, y, hpW, h); }

            int mpW = (int)System.Math.Round(bw * mpFrac);
            if (mpW > 0) { g.setColor(0x38BDF8); g.fillRect(x + bw + gap, y, mpW, h); }
        }

        private static void DrawText(mGraphics g, mFont font, string text, int x, int y, int align)
        {
            if (string.IsNullOrEmpty(text)) return;
            (font ?? mFont.tahoma_7_white)?.drawString(g, text, x, y, align);
        }

        private static string Truncate(mFont font, string s, int maxPx)
        {
            if (string.IsNullOrEmpty(s) || maxPx <= 12) return "";
            if (font == null) return s.Length > 24 ? s[..22] + ".." : s;
            if (font.getWidth(s) <= maxPx) return s;
            int dotsW = font.getWidth("..");
            int lo = 0, hi = s.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (font.getWidth(s[..mid]) + dotsW <= maxPx) lo = mid;
                else hi = mid - 1;
            }
            return lo > 0 ? s[..lo] + ".." : "";
        }

        private static string CleanStatus(string raw)
        {
            if (ModConfig.Paused) return "TAM DUNG";
            if (string.IsNullOrWhiteSpace(raw)) return "San sang";
            string s = raw.Replace(" · ", " - ").Replace("·", "-").Replace("—", "-").Replace("→", "->");
            int cskbIdx = s.IndexOf(" - CSKB ", StringComparison.OrdinalIgnoreCase);
            if (cskbIdx > 0) s = s[..cskbIdx];
            return s.Trim();
        }

        private static int PickAccentColor(string status, Char me)
        {
            if (ModConfig.Paused || me.isDie || me.cHP <= 0) return 0xEF4444;
            string low = ModConfig.Fold(status);
            if (low.Contains("boss", StringComparison.Ordinal) || low.Contains("chet", StringComparison.Ordinal)) return 0xEF4444;
            if (low.Contains("cho", StringComparison.Ordinal) || low.Contains("bay", StringComparison.Ordinal) || low.Contains("tau", StringComparison.Ordinal) || low.Contains("mua", StringComparison.Ordinal) || low.Contains("gd", StringComparison.Ordinal)) return 0xF59E0B;
            return 0x10B981;
        }

        private static mFont PickStatusFont(string status)
        {
            if (ModConfig.Paused) return mFont.tahoma_7b_red;
            string low = ModConfig.Fold(status);
            if (low.Contains("boss", StringComparison.Ordinal) || low.Contains("chet", StringComparison.Ordinal)) return mFont.tahoma_7b_red;
            if (low.Contains("cho", StringComparison.Ordinal) || low.Contains("bay", StringComparison.Ordinal) || low.Contains("tau", StringComparison.Ordinal) || low.Contains("mua", StringComparison.Ordinal) || low.Contains("gd", StringComparison.Ordinal)) return mFont.tahoma_7_yellow;
            return mFont.tahoma_7_white;
        }

        private static int CountBagItem(Item[] arr, int tplId)
        {
            if (arr == null) return 0;
            int sum = 0;
            for (int i = 0; i < arr.Length; i++)
                if (arr[i]?.template != null && arr[i].template.id == tplId)
                    sum += System.Math.Max(1, arr[i].quantity);
            return sum;
        }

        public static string FormatCompact(long v)
        {
            if (v >= 1_000_000_000L) return (v / 1_000_000_000.0).ToString("0.00", CultureInfo.InvariantCulture) + "B";
            if (v >= 1_000_000L) return (v / 1_000_000.0).ToString("0.0", CultureInfo.InvariantCulture) + "M";
            if (v >= 1_000L) return (v / 1_000.0).ToString("0.0", CultureInfo.InvariantCulture) + "K";
            return v.ToString(CultureInfo.InvariantCulture);
        }
    }
}
