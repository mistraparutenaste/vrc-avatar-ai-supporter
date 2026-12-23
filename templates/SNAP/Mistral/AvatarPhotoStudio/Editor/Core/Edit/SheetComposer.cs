using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>紹介シート(お披露目テンプレ)の型。枠の位置は割合(左下原点)</summary>
    public sealed class SheetTemplate
    {
        public string Name;
        public int Width, Height;          // 元の大きさ(px)
        public Rect[] Slots;               // 写真の枠
        public Vector2 TitlePos; public int TitleAlign; public float TitleSize;
        public Vector2 SubPos; public float SubSize;
        public Vector2 CreditsPos; public int CreditsAlign; public float CreditsSize; public bool CreditsOneLine;
        public Vector2 DatePos; public int DateAlign;
        public Rect AccentBar;             // 題名の横の色の帯
        public int VAlignTitle = 1;        // 題名の縦の寄せ(1 = 上端を合わせる)
        public bool IsReferenceSheet;      // 設定資料(三面図):カラーパレット・身長ガイド・スペック欄を描く
        public bool IsDynamicGrid;         // 表情カタログ:写真の枚数に応じて枠・高さを動的計算する

        public float Aspect => (float)Width / Height;
    }

    /// <summary>SheetDoc に合わせて解決されたレイアウト(固定テンプレはそのまま、表情カタログは枚数に応じて動的生成)</summary>
    public sealed class ResolvedSheet
    {
        public SheetTemplate Template;
        public int Width, Height;
        public Rect[] Slots;
        public Rect[] LabelRects; // 枠ラベルの位置(割合・左下原点)。null なら枠ラベルなし
        public int Columns;
        public int Rows;
    }

    /// <summary>紹介シートのテンプレと配色</summary>
    public static class SheetTemplates
    {
        const float M = 0.035f; // 外側の余白

        public const int ReferenceSheetIndex = 5;
        public const int ExpressionCatalogIndex = 6;
        public const int MaxCatalogSlots = 30;

        /// <summary>設定資料(三面図)の既定枠ラベル</summary>
        public static readonly string[] DefaultReferenceLabels = { "FRONT", "SIDE", "BACK", "FACE" };

        public static readonly SheetTemplate[] All =
        {
            // 0: お披露目(1 枚・4:5)
            new SheetTemplate
            {
                Name = "お披露目(1 枚)", Width = 1080, Height = 1350,
                Slots = new[] { new Rect(0.045f, 0.255f, 0.91f, 0.71f) },
                TitlePos = new Vector2(0.075f, 0.215f), TitleAlign = 0, TitleSize = 0.075f,
                SubPos = new Vector2(0.075f, 0.13f), SubSize = 0.045f,
                CreditsPos = new Vector2(0.945f, 0.215f), CreditsAlign = 2, CreditsSize = 0.034f,
                DatePos = new Vector2(0.945f, 0.03f), DateAlign = 2,
                AccentBar = new Rect(0.045f, 0.12f, 0.012f, 0.1f),
            },
            // 1: ツーショット(2 枚・16:9)
            new SheetTemplate
            {
                Name = "ツーショット(2 枚)", Width = 1920, Height = 1080,
                Slots = new[] { new Rect(M, 0.21f, 0.5f - M * 1.4f, 1f - 0.21f - M * 1.6f), new Rect(0.5f + M * 0.4f, 0.21f, 0.5f - M * 1.4f, 1f - 0.21f - M * 1.6f) },
                TitlePos = new Vector2(M + 0.02f, 0.18f), TitleAlign = 0, TitleSize = 0.075f,
                SubPos = new Vector2(M + 0.02f, 0.085f), SubSize = 0.045f,
                CreditsPos = new Vector2(1f - M, 0.18f), CreditsAlign = 2, CreditsSize = 0.034f,
                DatePos = new Vector2(1f - M, 0.025f), DateAlign = 2,
                AccentBar = new Rect(M, 0.07f, 0.007f, 0.11f),
            },
            // 2: 紹介シート 4(左に大きく 1 枚、右に 3 枚・16:9)
            new SheetTemplate
            {
                Name = "紹介シート(4 枚)", Width = 1920, Height = 1080,
                Slots = new[]
                {
                    new Rect(M, M * 1.6f, 0.5f, 1f - M * 3.2f),
                    new Rect(0.565f, 0.40f, 0.123f, 0.41f), new Rect(0.701f, 0.40f, 0.123f, 0.41f), new Rect(0.837f, 0.40f, 0.123f, 0.41f),
                },
                TitlePos = new Vector2(0.578f, 0.955f), TitleAlign = 0, TitleSize = 0.07f,
                SubPos = new Vector2(0.578f, 0.86f), SubSize = 0.04f,
                CreditsPos = new Vector2(0.565f, 0.36f), CreditsAlign = 0, CreditsSize = 0.034f,
                DatePos = new Vector2(1f - M, 0.035f), DateAlign = 2,
                AccentBar = new Rect(0.565f, 0.85f, 0.006f, 0.11f),
            },
            // 3: 紹介シート 6(3×2・16:9)
            new SheetTemplate
            {
                Name = "紹介シート(6 枚)", Width = 1920, Height = 1080,
                Slots = Grid(3, 2, new Rect(M, 0.13f, 1f - M * 2f, 0.72f), 0.012f),
                TitlePos = new Vector2(M + 0.015f, 0.965f), TitleAlign = 0, TitleSize = 0.065f,
                SubPos = new Vector2(1f - M, 0.94f), SubSize = 0.04f,
                CreditsPos = new Vector2(M, 0.035f), CreditsAlign = 0, CreditsSize = 0.032f, CreditsOneLine = true,
                DatePos = new Vector2(1f - M, 0.035f), DateAlign = 2,
                AccentBar = new Rect(M, 0.875f, 0.006f, 0.09f),
            },
            // 4: 縦長お披露目(3 枚・9:16)
            new SheetTemplate
            {
                Name = "縦長お披露目(3 枚)", Width = 1080, Height = 1920,
                Slots = new[] { new Rect(0.05f, 0.40f, 0.9f, 0.565f), new Rect(0.05f, 0.155f, 0.44f, 0.23f), new Rect(0.51f, 0.155f, 0.44f, 0.23f) },
                TitlePos = new Vector2(0.08f, 0.135f), TitleAlign = 0, TitleSize = 0.065f,
                SubPos = new Vector2(0.08f, 0.085f), SubSize = 0.04f,
                CreditsPos = new Vector2(0.95f, 0.135f), CreditsAlign = 2, CreditsSize = 0.03f,
                DatePos = new Vector2(0.95f, 0.02f), DateAlign = 2,
                AccentBar = new Rect(0.05f, 0.08f, 0.012f, 0.055f),
            },
            // 5: 設定資料(三面図・16:9)
            new SheetTemplate
            {
                Name = "設定資料(三面図)", Width = 1920, Height = 1080, IsReferenceSheet = true,
                Slots = new[]
                {
                    new Rect(0.032f, 0.085f, 0.198f, 0.760f), // 0: 正面(FRONT)
                    new Rect(0.242f, 0.085f, 0.198f, 0.760f), // 1: 横(SIDE)
                    new Rect(0.452f, 0.085f, 0.198f, 0.760f), // 2: 後ろ(BACK)
                    new Rect(0.675f, 0.505f, 0.293f, 0.340f), // 3: 顔アップ(FACE)
                },
                TitlePos = new Vector2(0.048f, 0.962f), TitleAlign = 0, TitleSize = 0.058f,
                SubPos = new Vector2(0.968f, 0.955f), SubSize = 0.038f,
                CreditsPos = new Vector2(0.675f, 0.21f), CreditsAlign = 0, CreditsSize = 0.026f,
                DatePos = new Vector2(0.968f, 0.028f), DateAlign = 2,
                AccentBar = new Rect(0.032f, 0.885f, 0.006f, 0.078f),
            },
            // 6: 表情カタログ(枚数に応じた動的グリッド)
            new SheetTemplate
            {
                Name = "表情カタログ", Width = 1920, Height = 1080, IsDynamicGrid = true,
                Slots = Grid(4, 2, new Rect(M, 0.10f, 1f - M * 2f, 0.76f), 0.012f),
                TitlePos = new Vector2(0.048f, 0.962f), TitleAlign = 0, TitleSize = 0.055f,
                SubPos = new Vector2(0.965f, 0.955f), SubSize = 0.036f,
                CreditsPos = new Vector2(0.035f, 0.025f), CreditsAlign = 0, CreditsSize = 0.026f, CreditsOneLine = true,
                DatePos = new Vector2(0.965f, 0.025f), DateAlign = 2,
                AccentBar = new Rect(0.035f, 0.895f, 0.006f, 0.068f),
            },
        };

        public static string[] Names
        {
            get
            {
                var n = new string[All.Length];
                for (int i = 0; i < n.Length; i++) n[i] = All[i].Name;
                return n;
            }
        }

        public static readonly (string name, Color bg, Color text, Color accent)[] Palettes =
        {
            ("白", Color.white, new Color(0.15f, 0.15f, 0.2f), new Color(1f, 0.45f, 0.6f)),
            ("黒", new Color(0.08f, 0.08f, 0.1f), new Color(0.96f, 0.96f, 0.98f), new Color(0.95f, 0.78f, 0.35f)),
            ("パステル", new Color(1f, 0.94f, 0.96f), new Color(0.3f, 0.23f, 0.33f), new Color(0.55f, 0.72f, 0.98f)),
            ("夜", new Color(0.1f, 0.12f, 0.23f), new Color(0.93f, 0.92f, 1f), new Color(0.62f, 0.55f, 1f)),
        };

        /// <summary>SheetDoc に合わせて枠配列・出力解像度を解決する(動的グリッド対応)</summary>
        public static ResolvedSheet Resolve(SheetDoc doc)
        {
            int idx = doc != null ? Mathf.Clamp(doc.Template, 0, All.Length - 1) : 0;
            var t = All[idx];
            if (!t.IsDynamicGrid)
            {
                Rect[] labels = null;
                if (t.IsReferenceSheet)
                {
                    labels = new Rect[t.Slots.Length];
                    for (int i = 0; i < 3 && i < t.Slots.Length; i++)
                        labels[i] = new Rect(t.Slots[i].x, 0.036f, t.Slots[i].width, 0.040f);
                    if (t.Slots.Length > 3)
                        labels[3] = new Rect(t.Slots[3].x, t.Slots[3].yMax + 0.004f, t.Slots[3].width, 0.030f);
                }
                return new ResolvedSheet { Template = t, Width = t.Width, Height = t.Height, Slots = t.Slots, LabelRects = labels };
            }

            // 表情カタログ:写真の枚数(空なら見本 8 枠)から列数・行数・高さを自動計算する
            int photoCount = 0;
            if (doc != null && doc.Photos != null)
            {
                for (int i = doc.Photos.Count - 1; i >= 0; i--)
                    if (!string.IsNullOrEmpty(doc.Photos[i])) { photoCount = i + 1; break; }
            }
            int count = photoCount > 0 ? Mathf.Clamp(photoCount, 1, MaxCatalogSlots) : 8;
            int cols = doc != null && doc.GridColumns >= 3 && doc.GridColumns <= 6
                ? doc.GridColumns
                : (count <= 4 ? 2 : count <= 6 ? 3 : count <= 16 ? 4 : count <= 25 ? 5 : 6);
            int rows = Mathf.CeilToInt(count / (float)cols);

            const int W = 1920;
            const float marginX = 64f, headerH = 128f, footerH = 62f, gapX = 20f, gapY = 22f;
            float labelH = (doc == null || doc.ShowSlotLabels) ? 34f : 0f;
            float cellW = (W - marginX * 2f - gapX * (cols - 1)) / cols;
            float imgH = cellW; // 正方形(1:1)の顔アイコンに揃える
            float rawH = headerH + footerH + rows * (imgH + labelH) + gapY * Mathf.Max(0, rows - 1);
            // 1〜2 段(最大 8 枚)は X 投稿に最適な 16:9(1920×1080)に収め、3 段以上で縦に伸ばす
            int H = rows <= 2 ? 1080 : Mathf.Clamp(Mathf.RoundToInt(rawH), 1080, 2400);

            // 高さが上限(2400)に収まるよう、または 1080 へ綺麗に収まるようセル高さを計算
            float availH = H - headerH - footerH - gapY * Mathf.Max(0, rows - 1) - rows * labelH;
            imgH = Mathf.Min(cellW, Mathf.Max(40f, availH / rows));
            float usedGridH = rows * (imgH + labelH) + gapY * Mathf.Max(0, rows - 1);
            float topStart = H - headerH - Mathf.Max(0f, (H - headerH - footerH - usedGridH) * 0.5f);

            var slots = new Rect[count];
            var lbls = new Rect[count];
            for (int i = 0; i < count; i++)
            {
                int r = i / cols;
                int c = i % cols;
                float x = marginX + c * (cellW + gapX);
                // セルの横幅が画像高さより広いときは正方形を中央に置く
                float drawW = Mathf.Min(cellW, imgH * 1.15f);
                float ox = x + (cellW - drawW) * 0.5f;
                float cellTop = topStart - r * (imgH + labelH + gapY);
                float imgBottom = cellTop - imgH;
                slots[i] = new Rect(ox / W, imgBottom / H, drawW / W, imgH / H);
                lbls[i] = new Rect(x / W, (imgBottom - labelH) / H, cellW / W, labelH / H);
            }

            return new ResolvedSheet
            {
                Template = t,
                Width = W,
                Height = H,
                Slots = slots,
                LabelRects = lbls,
                Columns = cols,
                Rows = rows,
            };
        }

        static Rect[] Grid(int cols, int rows, Rect area, float gap)
        {
            var list = new List<Rect>();
            float w = (area.width - gap * (cols - 1)) / cols, h = (area.height - gap * 1.78f * (rows - 1)) / rows;
            for (int r = rows - 1; r >= 0; r--)
            for (int c = 0; c < cols; c++)
                list.Add(new Rect(area.x + c * (w + gap), area.y + r * (h + gap * 1.78f), w, h));
            return list.ToArray();
        }
    }

    /// <summary>紹介シートを描く(背景 → 写真 → 付属要素 → 文字 → 透かし)。PhotoComposer の描き方を使う</summary>
    public static class SheetComposer
    {
        /// <summary>
        /// 描く(真っすぐなアルファの RenderTexture。呼び出し側で破棄する)。
        /// photo(i) = i 番目の枠の写真(無ければ null)。maxLongSide = 長辺の上限(0 で元の大きさ)
        /// </summary>
        public static RenderTexture Compose(PhotoComposer composer, SheetDoc doc, Func<int, Texture2D> photo, EditSettings watermark, int maxLongSide = 0)
        {
            var mat = composer.Mat;
            if (mat == null) throw new InvalidOperationException("仕上げのシェーダーが見つからないか、この環境では使えません。");
            doc.Sanitize();
            var resolved = SheetTemplates.Resolve(doc);
            var t = resolved.Template;
            float scale = maxLongSide > 0 ? Mathf.Min(1f, maxLongSide / (float)Mathf.Max(resolved.Width, resolved.Height)) : 1f;
            int W = Mathf.Max(1, Mathf.RoundToInt(resolved.Width * scale)), H = Mathf.Max(1, Mathf.RoundToInt(resolved.Height * scale));
            float s = Mathf.Min(W, H);

            var prev = RenderTexture.active;
            var result = PhotoComposer.NewRT(W, H);
            RenderTexture tmpA = PhotoComposer.Temp(W, H), tmpB = PhotoComposer.Temp(W, H), straight = null;
            try
            {
                RenderTexture.active = result;
                GL.Clear(false, true, Color.clear);
                PhotoComposer.FillRect(mat, result, new Rect(0, 0, W, H), doc.Background);

                bool lightBg = doc.Background.grayscale > 0.5f;
                var shadow = new Color(0f, 0f, 0f, lightBg ? 0.14f : 0.35f);
                var cardBg = t.IsReferenceSheet || t.IsDynamicGrid
                    ? (lightBg ? Color.Lerp(doc.Background, new Color(0.93f, 0.94f, 0.96f, 1f), 0.7f) : Color.Lerp(doc.Background, new Color(0.18f, 0.19f, 0.24f, 1f), 0.55f))
                    : doc.Background;

                // 設定資料:カードの背景を先に塗り、その上にうっすら水平ガイド線を敷く(透過アバターの後ろに揃って見える)
                if (t.IsReferenceSheet)
                {
                    for (int i = 0; i < resolved.Slots.Length; i++)
                    {
                        var r = Px(resolved.Slots[i], W, H);
                        if (photo?.Invoke(i) != null) PhotoComposer.FillRect(mat, result, r, cardBg);
                    }
                    if (doc.ShowHeight) DrawReferenceGuides(mat, result, resolved, doc, W, H);
                }

                // 写真
                for (int i = 0; i < resolved.Slots.Length; i++)
                {
                    var r = Px(resolved.Slots[i], W, H);
                    if (!t.IsReferenceSheet)
                        PhotoComposer.FillRect(mat, result, new Rect(r.x + s * 0.004f, r.y - s * 0.004f, r.width, r.height), shadow);
                    var tex = photo?.Invoke(i);
                    if (tex == null)
                    {
                        PhotoComposer.FillRect(mat, result, r, lightBg ? new Color(0.86f, 0.86f, 0.88f) : new Color(0.25f, 0.25f, 0.3f));
                        string ph = t.IsReferenceSheet && i < SheetTemplates.DefaultReferenceLabels.Length
                            ? SheetTemplates.DefaultReferenceLabels[i]
                            : "写真 " + (i + 1);
                        var hint = EditLayer.NewText(ph);
                        hint.Color = new Color(0.5f, 0.5f, 0.55f); hint.Outline = 0f; hint.Font = doc.Font;
                        composer.Text.Draw(mat, result, tmpA, tmpB, hint, Mathf.Min(r.height * 0.12f, s * 0.045f), r.center, 0f);
                        continue;
                    }
                    if (!t.IsReferenceSheet) PhotoComposer.FillRect(mat, result, r, cardBg);
                    var uv = CoverUv((float)tex.width / tex.height, r.width / r.height, doc.FocusOf(i));
                    PhotoComposer.DrawQuad(mat, result, tex, r.center, r.size, 0f, uv, Vector4.one);
                }

                // 設定資料:枠ラベル・カラーパレット帯・身長・スペック・クレジット
                if (t.IsReferenceSheet)
                {
                    DrawReferenceExtras(composer, mat, result, tmpA, tmpB, resolved, doc, W, H);
                }
                else if (t.IsDynamicGrid)
                {
                    DrawCatalogLabels(composer, mat, result, tmpA, tmpB, resolved, doc, W, H);
                }

                // ヘッダー(色の帯・題名・副題・日付・クレジット)
                if (t.IsDynamicGrid)
                {
                    // 動的高さでもヘッダー・フッターが一定pxで美しく収まるようピクセル基準で配置する
                    float barW = W * 0.006f, barH = 68f * scale, barX = 64f * scale, barY = H - 96f * scale;
                    PhotoComposer.FillRect(mat, result, new Rect(barX, barY, barW, barH), doc.Accent);
                    DrawTextPx(composer, mat, result, tmpA, tmpB, doc.Title, doc, new Vector2(barX + barW + 16f * scale, H - 30f * scale), 0, 1, 52f * scale, doc.TextColor, true, W, H);
                    DrawTextPx(composer, mat, result, tmpA, tmpB, doc.Subtitle, doc, new Vector2(W - 64f * scale, H - 40f * scale), 2, 1, 34f * scale, doc.Accent, true, W, H);
                    string credits = string.Join("   /   ", CreditLines(doc.Credits));
                    DrawTextPx(composer, mat, result, tmpA, tmpB, credits, doc, new Vector2(64f * scale, 22f * scale), 0, -1, 24f * scale, doc.TextColor, false, W, H);
                    if (doc.ShowDate)
                    {
                        string date = string.IsNullOrEmpty(doc.Date) ? DateTime.Now.ToString("yyyy.MM.dd") : doc.Date;
                        var dc = doc.TextColor; dc.a *= 0.6f;
                        DrawTextPx(composer, mat, result, tmpA, tmpB, date, doc, new Vector2(W - 64f * scale, 22f * scale), 2, -1, 24f * scale, dc, false, W, H);
                    }
                }
                else
                {
                    PhotoComposer.FillRect(mat, result, Px(t.AccentBar, W, H), doc.Accent);
                    DrawText(composer, mat, result, tmpA, tmpB, doc.Title, doc, t.TitlePos, t.TitleAlign, t.VAlignTitle, t.TitleSize, doc.TextColor, true, W, H);
                    DrawText(composer, mat, result, tmpA, tmpB, doc.Subtitle, doc, t.SubPos, t.TitleAlign == 0 && t.SubPos.x > 0.5f ? 2 : t.TitleAlign,
                        1, t.SubSize, doc.Accent, true, W, H);
                    if (!t.IsReferenceSheet)
                    {
                        string credits = t.CreditsOneLine ? string.Join("   /   ", CreditLines(doc.Credits)) : string.Join("\n", CreditLines(doc.Credits));
                        DrawText(composer, mat, result, tmpA, tmpB, credits, doc, t.CreditsPos, t.CreditsAlign, t.CreditsOneLine ? -1 : 1, t.CreditsSize, doc.TextColor, false, W, H);
                    }
                    if (doc.ShowDate)
                    {
                        string date = string.IsNullOrEmpty(doc.Date) ? DateTime.Now.ToString("yyyy.MM.dd") : doc.Date;
                        var dc = doc.TextColor; dc.a *= 0.6f;
                        DrawText(composer, mat, result, tmpA, tmpB, date, doc, t.DatePos, t.DateAlign, -1, 0.026f, dc, false, W, H);
                    }
                }

                if (watermark != null && watermark.HasWatermark && !doc.NoWatermark)
                {
                    var wm = watermark.WatermarkLayer((float)W / H, out bool image);
                    var (center, size) = composer.LayerBox(wm, W, H);
                    if (image)
                    {
                        var tex = composer.GetImage(wm.ImagePath);
                        if (tex != null) PhotoComposer.DrawQuad(mat, result, tex, center, size, 0f, new Rect(0, 0, 1, 1), new Vector4(1, 1, 1, wm.Opacity));
                    }
                    else composer.Text.Draw(mat, result, tmpA, tmpB, wm, wm.Size * s, center, 0f);
                }

                straight = PhotoComposer.Temp(W, H);
                Graphics.Blit(result, straight, mat, PhotoComposer.PassUnpremultiply);
                Graphics.Blit(straight, result);
                return result;
            }
            catch
            {
                PhotoComposer.Free(result);
                throw;
            }
            finally
            {
                RenderTexture.active = prev;
                PhotoComposer.Release(tmpA); PhotoComposer.Release(tmpB); PhotoComposer.Release(straight);
            }
        }

        // ---- 設定資料(三面図)の付属要素 -------------------------------------------

        static void DrawReferenceGuides(Material mat, RenderTexture target, ResolvedSheet resolved, SheetDoc doc, int W, int H)
        {
            if (resolved.Slots.Length < 3) return;
            var s0 = Px(resolved.Slots[0], W, H);
            var s2 = Px(resolved.Slots[2], W, H);
            float lineH = Mathf.Max(1f, H * 0.0018f);
            var lineCol = doc.TextColor;
            lineCol.a = 0.16f;
            float left = s0.xMin, width = s2.xMax - s0.xMin;
            // 頭頂・目線・腰・足元の目安ライン(等倍平行投影の水平揃えが視覚的に伝わる)
            float[] ratios = { 0.065f, 0.50f, 0.935f };
            foreach (float ratio in ratios)
            {
                float y = s0.yMin + s0.height * ratio;
                PhotoComposer.FillRect(mat, target, new Rect(left, y, width, lineH), lineCol);
            }
            // 左端の縦スケールバー
            float barX = Mathf.Max(4f, left - W * 0.012f);
            float yBot = s0.yMin + s0.height * 0.065f;
            float yTop = s0.yMin + s0.height * 0.935f;
            var barCol = doc.Accent;
            barCol.a = 0.55f;
            PhotoComposer.FillRect(mat, target, new Rect(barX, yBot, Mathf.Max(2f, W * 0.0018f), yTop - yBot), barCol);
            PhotoComposer.FillRect(mat, target, new Rect(barX - W * 0.003f, yBot, W * 0.008f, lineH), barCol);
            PhotoComposer.FillRect(mat, target, new Rect(barX - W * 0.003f, yTop, W * 0.008f, lineH), barCol);
        }

        static void DrawReferenceExtras(PhotoComposer composer, Material mat, RenderTexture target, RenderTexture tmpA, RenderTexture tmpB,
            ResolvedSheet resolved, SheetDoc doc, int W, int H)
        {
            var muted = doc.TextColor;
            muted.a *= 0.72f;
            var divider = doc.TextColor;
            divider.a = 0.18f;

            // 枠ラベル(FRONT / SIDE / BACK / FACE)
            if (doc.ShowSlotLabels && resolved.LabelRects != null)
            {
                for (int i = 0; i < resolved.LabelRects.Length; i++)
                {
                    string def = i < SheetTemplates.DefaultReferenceLabels.Length ? SheetTemplates.DefaultReferenceLabels[i] : "";
                    string lbl = doc.LabelOf(i, def);
                    if (string.IsNullOrEmpty(lbl)) continue;
                    var r = Px(resolved.LabelRects[i], W, H);
                    DrawTextPx(composer, mat, target, tmpA, tmpB, lbl, doc, new Vector2(r.center.x, r.center.y), 1, 0, H * 0.022f, muted, true, W, H);
                }
            }

            // 右列の情報ブロック(上から順に積む:カラーパレット → 身長/スペック → クレジット)
            float colX = W * 0.675f;
            float colW = W * 0.293f;
            float cursorY = H * 0.485f; // 顔アップ(yMin = 0.505)のすぐ下

            if (doc.ShowPalette && doc.PaletteColors != null && doc.PaletteColors.Count > 0)
            {
                DrawTextPx(composer, mat, target, tmpA, tmpB, "COLOR PALETTE", doc, new Vector2(colX, cursorY), 0, 1, H * 0.021f, doc.Accent, true, W, H);
                cursorY -= H * 0.032f;

                int count = Mathf.Min(doc.PaletteColors.Count, 8);
                int cols = count <= 6 ? count : 4;
                int rows = Mathf.CeilToInt(count / (float)cols);
                float gap = W * 0.006f;
                float swW = (colW - gap * (cols - 1)) / cols;
                float swH = rows == 1 ? H * 0.056f : H * 0.038f;
                float hexH = H * 0.022f;
                float border = Mathf.Max(1f, H * 0.0016f);
                var borderCol = doc.TextColor; borderCol.a = 0.25f;

                for (int i = 0; i < count; i++)
                {
                    int r = i / cols, c = i % cols;
                    float x = colX + c * (swW + gap);
                    float y = cursorY - r * (swH + hexH + H * 0.012f) - swH;
                    PhotoComposer.FillRect(mat, target, new Rect(x - border, y - border, swW + border * 2f, swH + border * 2f), borderCol);
                    PhotoComposer.FillRect(mat, target, new Rect(x, y, swW, swH), doc.PaletteColors[i]);
                    string hex = ColorPaletteExtractor.ToHex(doc.PaletteColors[i]);
                    DrawTextPx(composer, mat, target, tmpA, tmpB, hex, doc, new Vector2(x + swW * 0.5f, y - H * 0.005f), 1, 1, H * 0.015f, muted, false, W, H);
                }
                cursorY -= rows * (swH + hexH + H * 0.012f) + H * 0.010f;
            }

            bool hasHeight = doc.ShowHeight && !string.IsNullOrWhiteSpace(doc.HeightText);
            bool hasSpec = doc.ShowSpec && !string.IsNullOrWhiteSpace(doc.SpecText);
            if (hasHeight || hasSpec)
            {
                PhotoComposer.FillRect(mat, target, new Rect(colX, cursorY, colW, Mathf.Max(1f, H * 0.0016f)), divider);
                cursorY -= H * 0.016f;
            }
            if (hasHeight)
            {
                DrawTextPx(composer, mat, target, tmpA, tmpB, "HEIGHT   " + doc.HeightText, doc, new Vector2(colX, cursorY), 0, 1, H * 0.025f, doc.TextColor, true, W, H);
                cursorY -= H * 0.040f;
            }
            if (hasSpec)
            {
                DrawTextPx(composer, mat, target, tmpA, tmpB, "SPEC", doc, new Vector2(colX, cursorY), 0, 1, H * 0.019f, doc.Accent, true, W, H);
                cursorY -= H * 0.028f;
                DrawTextPx(composer, mat, target, tmpA, tmpB, doc.SpecText, doc, new Vector2(colX, cursorY), 0, 1, H * 0.020f, doc.TextColor, false, W, H);
                int specLines = doc.SpecText.Split('\n').Length;
                cursorY -= (specLines * 0.028f + 0.016f) * H;
            }

            string credits = string.Join("\n", CreditLines(doc.Credits));
            if (!string.IsNullOrWhiteSpace(credits) && cursorY > H * 0.08f)
            {
                PhotoComposer.FillRect(mat, target, new Rect(colX, cursorY, colW, Mathf.Max(1f, H * 0.0016f)), divider);
                cursorY -= H * 0.016f;
                DrawTextPx(composer, mat, target, tmpA, tmpB, credits, doc, new Vector2(colX, cursorY), 0, 1, H * 0.024f, doc.TextColor, false, W, H);
            }
        }

        // ---- 表情カタログの枠ラベル -----------------------------------------------

        static void DrawCatalogLabels(PhotoComposer composer, Material mat, RenderTexture target, RenderTexture tmpA, RenderTexture tmpB,
            ResolvedSheet resolved, SheetDoc doc, int W, int H)
        {
            if (!doc.ShowSlotLabels || resolved.LabelRects == null) return;
            for (int i = 0; i < resolved.Slots.Length && i < resolved.LabelRects.Length; i++)
            {
                string lbl = doc.LabelOf(i);
                if (string.IsNullOrWhiteSpace(lbl)) continue;
                var lr = Px(resolved.LabelRects[i], W, H);
                if (lr.height < 4f) continue;
                float fontPx = Mathf.Clamp(lr.height * 0.62f, 12f, 26f);
                DrawTextPx(composer, mat, target, tmpA, tmpB, lbl, doc, new Vector2(lr.center.x, lr.center.y), 1, 0, fontPx, doc.TextColor, true, W, H);
            }
        }

        static IEnumerable<string> CreditLines(string credits)
        {
            foreach (var raw in (credits ?? "").Replace("\r\n", "\n").Split('\n'))
            {
                string line = raw.Trim();
                // 「衣装:」のように、項目名だけで中身が空の行は出さない
                if (line.Length == 0 || line.EndsWith(":") || line.EndsWith("：")) continue;
                yield return line;
            }
        }

        static void DrawText(PhotoComposer composer, Material mat, RenderTexture target, RenderTexture tmpA, RenderTexture tmpB, string text, SheetDoc doc,
            Vector2 pos, int align, int valign, float size, Color color, bool bold, int W, int H)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var l = EditLayer.NewText(text);
            l.Position = pos; l.Align = align; l.VAlign = valign; l.Size = size; l.Color = color; l.Bold = bold; l.Outline = 0f; l.Font = doc.Font;
            var (center, _) = composer.LayerBox(l, W, H);
            composer.Text.Draw(mat, target, tmpA, tmpB, l, size * Mathf.Min(W, H), center, 0f);
        }

        static void DrawTextPx(PhotoComposer composer, Material mat, RenderTexture target, RenderTexture tmpA, RenderTexture tmpB, string text, SheetDoc doc,
            Vector2 posPx, int align, int valign, float sizePx, Color color, bool bold, int W, int H)
        {
            if (string.IsNullOrWhiteSpace(text) || sizePx < 1f) return;
            float s = Mathf.Min(W, H);
            var l = EditLayer.NewText(text);
            l.Position = new Vector2(posPx.x / W, posPx.y / H);
            l.Align = align; l.VAlign = valign; l.Size = sizePx / s; l.Color = color; l.Bold = bold; l.Outline = 0f; l.Font = doc.Font;
            var (center, _) = composer.LayerBox(l, W, H);
            composer.Text.Draw(mat, target, tmpA, tmpB, l, sizePx, center, 0f);
        }

        /// <summary>枠の位置(px・左下原点)</summary>
        public static Rect SlotPx(SheetTemplate t, int i, int W, int H) => Px(t.Slots[i], W, H);

        /// <summary>解決済みレイアウトの枠の位置(px・左下原点)</summary>
        public static Rect SlotPx(ResolvedSheet r, int i, int W, int H) => Px(r.Slots[i], W, H);

        static Rect Px(Rect r, int W, int H) => new Rect(r.x * W, r.y * H, r.width * W, r.height * H);

        /// <summary>枠いっぱいに合わせるときの、写真の使う範囲(focus = 0〜1 で見せる位置)</summary>
        public static Rect CoverUv(float photoAspect, float slotAspect, Vector2 focus)
        {
            if (photoAspect > slotAspect)
            {
                float w = slotAspect / photoAspect;
                return new Rect((1f - w) * focus.x, 0f, w, 1f);
            }
            float h = photoAspect / slotAspect;
            return new Rect(0f, (1f - h) * focus.y, 1f, h);
        }
    }
}
