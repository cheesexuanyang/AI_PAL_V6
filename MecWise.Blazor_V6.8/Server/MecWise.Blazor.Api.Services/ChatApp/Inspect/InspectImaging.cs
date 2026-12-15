using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SkiaSharp;

namespace MecWise.Blazor.Api.Services.Inspect
{
    /// <summary>One box to draw: 0-1000 scale coordinates plus its label.</summary>
    public class InspectBox
    {
        public float X1, Y1, X2, Y2;
        /// <summary>The finding's table row number (1-based).</summary>
        public int Number;
        /// <summary>What the chip says, e.g. "3 · leaf curl · high" (the table row number first).</summary>
        public string Label;
        /// <summary>One colour per label, from <see cref="InspectImaging.ColorFor"/>. Default = the classic orange.</summary>
        public SKColor Color = new SKColor(0xD9, 0x77, 0x06);
        /// <summary>Drawn dashed when the model was less than 70% sure.</summary>
        public bool Dashed;
    }

    /// <summary>
    /// Image work for inspections, on SkiaSharp (already referenced by this project for upload downsizing).
    /// </summary>
    /// <remarks>
    /// Why a grid: proven in the 4-Sep-2026 spike - without a labelled grid the vision model places
    /// boxes from layout habit, not from pixels (the same coordinates came back for a sideways and
    /// an upright photo). With a 10x10 grid whose labels ARE the 0-1000 coordinates, every box landed
    /// on the right region. The grid goes on the copy the MODEL sees; the boxes are drawn on the
    /// CLEAN copy the USER sees. Both copies share the same 0-1000 scale, so nothing else changes.
    /// </remarks>
    public static class InspectImaging
    {
        /// <summary>Decode and apply the camera's EXIF orientation, so "up" is up before anything is measured.</summary>
        public static SKBitmap DecodeOriented(byte[] bytes)
        {
            using (var stream = new MemoryStream(bytes))
            using (var codec = SKCodec.Create(stream))
            {
                if (codec == null) throw new Exception("the image could not be decoded");
                SKBitmap bitmap = SKBitmap.Decode(codec);
                if (bitmap == null) throw new Exception("the image could not be decoded");
                return AutoOrient(bitmap, codec.EncodedOrigin);
            }
        }

        private static SKBitmap AutoOrient(SKBitmap bitmap, SKEncodedOrigin origin)
        {
            SKBitmap rotated;
            switch (origin)
            {
                case SKEncodedOrigin.BottomRight:
                    rotated = new SKBitmap(bitmap.Width, bitmap.Height);
                    using (var canvas = new SKCanvas(rotated))
                    {
                        canvas.RotateDegrees(180, bitmap.Width / 2f, bitmap.Height / 2f);
                        canvas.DrawBitmap(bitmap, 0, 0);
                    }
                    bitmap.Dispose();
                    return rotated;
                case SKEncodedOrigin.RightTop:
                    rotated = new SKBitmap(bitmap.Height, bitmap.Width);
                    using (var canvas = new SKCanvas(rotated))
                    {
                        canvas.Translate(rotated.Width, 0);
                        canvas.RotateDegrees(90);
                        canvas.DrawBitmap(bitmap, 0, 0);
                    }
                    bitmap.Dispose();
                    return rotated;
                case SKEncodedOrigin.LeftBottom:
                    rotated = new SKBitmap(bitmap.Height, bitmap.Width);
                    using (var canvas = new SKCanvas(rotated))
                    {
                        canvas.Translate(0, rotated.Height);
                        canvas.RotateDegrees(270);
                        canvas.DrawBitmap(bitmap, 0, 0);
                    }
                    bitmap.Dispose();
                    return rotated;
                default:
                    return bitmap;
            }
        }

        /// <summary>A copy no larger than maxEdge on its longest side (or a plain copy when already small).</summary>
        public static SKBitmap Fit(SKBitmap src, int maxEdge)
        {
            int w = src.Width, h = src.Height;
            if (w <= maxEdge && h <= maxEdge) return src.Copy();
            float ratio = (float)w / h;
            if (w >= h) { w = maxEdge; h = Math.Max(1, (int)Math.Round(maxEdge / ratio)); }
            else { h = maxEdge; w = Math.Max(1, (int)Math.Round(maxEdge * ratio)); }
            SKBitmap resized = src.Resize(new SKImageInfo(w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            if (resized == null) throw new Exception("the image could not be resized");
            return resized;
        }

        /// <summary>A fresh bitmap holding the given rectangle of the source (clipped to the source's edges).</summary>
        public static SKBitmap Crop(SKBitmap src, int x, int y, int w, int h)
        {
            int x1 = Math.Max(0, x), y1 = Math.Max(0, y);
            int x2 = Math.Min(src.Width, x + w), y2 = Math.Min(src.Height, y + h);
            if (x2 - x1 < 1 || y2 - y1 < 1) throw new Exception("the crop rectangle is empty");
            var dst = new SKBitmap(x2 - x1, y2 - y1);
            using (var canvas = new SKCanvas(dst))
            {
                canvas.DrawBitmap(src, new SKRect(x1, y1, x2, y2), new SKRect(0, 0, dst.Width, dst.Height));
            }
            return dst;
        }

        public static byte[] EncodeJpeg(SKBitmap bmp, int quality)
        {
            using (var image = SKImage.FromBitmap(bmp))
            using (var data = image.Encode(SKEncodedImageFormat.Jpeg, quality))
            {
                return data.ToArray();
            }
        }

        /// <summary>
        /// A small square JPEG of one finding, cut from the FULL-SIZE photo: the box plus
        /// <see cref="ThumbPad"/> of context on each side, for the findings table.
        /// </summary>
        /// <remarks>
        /// Padded rather than tight on purpose. A tight crop shows what the model boxed; a padded
        /// one shows whether it should have - enough leaf around the box to tell a real symptom
        /// from a detection sitting on a plant tag or the ground sheet. That judgement is the
        /// point of the column, because the trained model's weakness is false alarms, not misses.
        ///
        /// Square, because a column of mixed aspect ratios is unreadable; cut from the original
        /// rather than the display copy, because at 1280px a leaf-sized box is a few pixels.
        /// Box coordinates are on the 0-1000 scale (see InspectTask), not pixels.
        /// </remarks>
        public static byte[] CropThumbnail(SKBitmap original, double[] box1000, int size, int quality)
        {
            if (original == null || box1000 == null || box1000.Length != 4) return null;

            int W = original.Width, H = original.Height;
            double x1 = box1000[0] / 1000.0 * W, y1 = box1000[1] / 1000.0 * H;
            double x2 = box1000[2] / 1000.0 * W, y2 = box1000[3] / 1000.0 * H;
            if (x2 < x1) { double t = x1; x1 = x2; x2 = t; }
            if (y2 < y1) { double t = y1; y1 = y2; y2 = t; }

            double side = Math.Max(x2 - x1, y2 - y1) * (1 + 2 * ThumbPad);
            if (side < 8) side = 8;                       // a degenerate box still gets a usable picture
            side = Math.Min(side, Math.Min(W, H));
            double cx = (x1 + x2) / 2, cy = (y1 + y2) / 2;
            int wx = (int)Math.Round(Math.Min(Math.Max(0, cx - side / 2), Math.Max(0, W - side)));
            int wy = (int)Math.Round(Math.Min(Math.Max(0, cy - side / 2), Math.Max(0, H - side)));

            try
            {
                using (SKBitmap crop = Crop(original, wx, wy, (int)Math.Round(side), (int)Math.Round(side)))
                using (SKBitmap small = crop.Resize(new SKImageInfo(size, size), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)))
                {
                    if (small == null) return null;
                    return EncodeJpeg(small, quality);
                }
            }
            catch
            {
                return null;   // a thumbnail is a nicety; never fail an inspection over one
            }
        }

        /// <summary>Context kept around the box, as a fraction of its longest side.</summary>
        private const double ThumbPad = 0.6;

        /// <summary>
        /// The crop kept for the Inspection Review screen: the box plus <paramref name="pad"/> of
        /// context each side, square, at the photo's own resolution (long side capped at maxPx),
        /// with no box drawn - the screen draws the box itself from the row's BOX, so the picture
        /// stays clean. Null when the crop cannot be cut.
        /// </summary>
        public static byte[] CropPadded(SKBitmap original, double[] box1000, double pad, int maxPx, int quality)
        {
            if (original == null || box1000 == null || box1000.Length != 4) return null;

            int W = original.Width, H = original.Height;
            double x1 = box1000[0] / 1000.0 * W, y1 = box1000[1] / 1000.0 * H;
            double x2 = box1000[2] / 1000.0 * W, y2 = box1000[3] / 1000.0 * H;
            if (x2 < x1) { double t = x1; x1 = x2; x2 = t; }
            if (y2 < y1) { double t = y1; y1 = y2; y2 = t; }

            double side = Math.Max(x2 - x1, y2 - y1) * (1 + 2 * pad);
            if (side < 32) side = 32;
            side = Math.Min(side, Math.Min(W, H));
            double cx = (x1 + x2) / 2, cy = (y1 + y2) / 2;
            int wx = (int)Math.Round(Math.Min(Math.Max(0, cx - side / 2), Math.Max(0, W - side)));
            int wy = (int)Math.Round(Math.Min(Math.Max(0, cy - side / 2), Math.Max(0, H - side)));
            int s = (int)Math.Round(side);

            try
            {
                using (SKBitmap crop = Crop(original, wx, wy, s, s))
                {
                    if (crop.Width <= maxPx) return EncodeJpeg(crop, quality);
                    using (SKBitmap small = crop.Resize(new SKImageInfo(maxPx, maxPx), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)))
                    {
                        return small == null ? null : EncodeJpeg(small, quality);
                    }
                }
            }
            catch
            {
                return null;   // the row is still saved, without its picture
            }
        }

        /// <summary>
        /// The picture a double-check model judges: the same padded square as
        /// <see cref="CropThumbnail"/>, but bigger and WITH the finding's box drawn in magenta.
        /// </summary>
        /// <remarks>
        /// Ported from C:\yolo\v2\crop_verify_test.py. The padding lets the model recognise ground
        /// sheet or a plant tag - a tight crop of bare ground is grey texture and reads as mottling.
        /// The drawn box keeps the answer about THIS finding: without it the model may judge a
        /// neighbouring leaf, and the verdict no longer belongs to the row it is attached to.
        /// </remarks>
        public static byte[] CropForCheck(SKBitmap original, double[] box1000, int size, int quality)
        {
            if (original == null || box1000 == null || box1000.Length != 4) return null;

            int W = original.Width, H = original.Height;
            double x1 = box1000[0] / 1000.0 * W, y1 = box1000[1] / 1000.0 * H;
            double x2 = box1000[2] / 1000.0 * W, y2 = box1000[3] / 1000.0 * H;
            if (x2 < x1) { double t = x1; x1 = x2; x2 = t; }
            if (y2 < y1) { double t = y1; y1 = y2; y2 = t; }

            double side = Math.Max(x2 - x1, y2 - y1) * (1 + 2 * ThumbPad);
            if (side < 32) side = 32;
            side = Math.Min(side, Math.Min(W, H));
            double cx = (x1 + x2) / 2, cy = (y1 + y2) / 2;
            int wx = (int)Math.Round(Math.Min(Math.Max(0, cx - side / 2), Math.Max(0, W - side)));
            int wy = (int)Math.Round(Math.Min(Math.Max(0, cy - side / 2), Math.Max(0, H - side)));
            int s = (int)Math.Round(side);

            try
            {
                using (SKBitmap crop = Crop(original, wx, wy, s, s))
                using (SKBitmap big = crop.Resize(new SKImageInfo(size, size), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)))
                {
                    if (big == null) return null;
                    float k = size / (float)s;
                    using (var canvas = new SKCanvas(big))
                    using (var pen = new SKPaint { Color = new SKColor(255, 40, 200), StrokeWidth = 4, Style = SKPaintStyle.Stroke, IsAntialias = true })
                    {
                        canvas.DrawRect(new SKRect((float)(x1 - wx) * k, (float)(y1 - wy) * k, (float)(x2 - wx) * k, (float)(y2 - wy) * k), pen);
                    }
                    return EncodeJpeg(big, quality);
                }
            }
            catch
            {
                return null;   // that finding is reported as "not checked"; never fail an inspection over one
            }
        }

        /// <summary>The model's copy: a 10x10 grid whose labels are the 0-1000 coordinates.</summary>
        public static byte[] WithGrid(SKBitmap src)
        {
            using (var bmp = src.Copy())
            using (var canvas = new SKCanvas(bmp))
            {
                int w = bmp.Width, h = bmp.Height;
                float stroke = Math.Max(1.5f, Math.Min(w, h) / 500f);
                float fontSize = Math.Max(11f, Math.Min(w, h) / 40f);

                using (var line = new SKPaint { Color = new SKColor(0, 90, 255, 150), StrokeWidth = stroke, Style = SKPaintStyle.Stroke, IsAntialias = true })
                using (var chip = new SKPaint { Color = new SKColor(0, 90, 255, 210), Style = SKPaintStyle.Fill, IsAntialias = true })
                using (var text = new SKPaint { Color = SKColors.White, IsAntialias = true })
                using (var font = new SKFont(SKTypeface.Default, fontSize))
                {
                    for (int i = 0; i <= 10; i++)
                    {
                        float x = w * i / 10f, y = h * i / 10f;
                        canvas.DrawLine(x, 0, x, h, line);
                        canvas.DrawLine(0, y, w, y, line);
                        if (i < 10)
                        {
                            DrawChip(canvas, "x" + (i * 100), x + 3, 3, font, chip, text);
                            DrawChip(canvas, "y" + (i * 100), 3, y + 3, font, chip, text);
                        }
                    }
                }
                return EncodeJpeg(bmp, 85);
            }
        }

        /// <summary>
        /// Colours that read on foliage, soil, paper and skin alike; one per label. Order matters:
        /// the first label of a row's choice list gets the first colour, so the same agent always
        /// draws the same label in the same colour.
        /// </summary>
        private static readonly SKColor[] Palette =
        {
            new SKColor(0xF2, 0x8C, 0x28),   // orange
            new SKColor(0xF5, 0xD0, 0x33),   // yellow
            new SKColor(0x33, 0xC7, 0xE6),   // cyan
            new SKColor(0xE6, 0x4F, 0xB3),   // magenta
            new SKColor(0xA7, 0x7C, 0xFF),   // violet
            new SKColor(0xF0, 0x4E, 0x3E),   // red
            new SKColor(0xB5, 0xE8, 0x53),   // lime
            new SKColor(0x4C, 0x8D, 0xFF),   // blue
            new SKColor(0xF2, 0xF2, 0xF2),   // white
            new SKColor(0x8A, 0xDB, 0xA8),   // mint
        };

        /// <summary>
        /// The colour for a label: its position in the row's choice list when it has one, otherwise a
        /// stable pick from the label's own text, so free-text labels keep their colour between runs.
        /// </summary>
        public static SKColor ColorFor(string labelKey, IList<string> choices)
        {
            string key = (labelKey ?? string.Empty).Trim().ToLowerInvariant();
            if (key.Length == 0) return Palette[0];
            if (choices != null)
            {
                for (int i = 0; i < choices.Count; i++)
                {
                    if (string.Equals((choices[i] ?? string.Empty).Trim(), key, StringComparison.OrdinalIgnoreCase)) return Palette[i % Palette.Length];
                }
            }
            unchecked
            {
                int hash = 17;
                foreach (char c in key) hash = hash * 31 + c;
                return Palette[(hash & 0x7FFFFFFF) % Palette.Length];
            }
        }

        /// <summary>The user's copy: boxes and labels drawn on the clean image, one colour per label, dashed when unsure.</summary>
        public static byte[] WithBoxes(SKBitmap src, IList<InspectBox> boxes)
        {
            using (var bmp = src.Copy())
            using (var canvas = new SKCanvas(bmp))
            {
                int w = bmp.Width, h = bmp.Height;
                float stroke = Math.Max(2.5f, Math.Min(w, h) / 300f);
                float fontSize = Math.Max(12f, Math.Min(w, h) / 34f);

                using (var dash = SKPathEffect.CreateDash(new[] { stroke * 3f, stroke * 2.2f }, 0))
                using (var font = new SKFont(SKTypeface.Default, fontSize))
                {
                    var placedChips = new List<SKRect>();
                    foreach (var b in boxes)
                    {
                        float x1 = Clamp(Math.Min(b.X1, b.X2) / 1000f * w, 0, w), x2 = Clamp(Math.Max(b.X1, b.X2) / 1000f * w, 0, w);
                        float y1 = Clamp(Math.Min(b.Y1, b.Y2) / 1000f * h, 0, h), y2 = Clamp(Math.Max(b.Y1, b.Y2) / 1000f * h, 0, h);
                        if (x2 - x1 < 2) x2 = Math.Min(w, x1 + 2);
                        if (y2 - y1 < 2) y2 = Math.Min(h, y1 + 2);

                        using (var box = new SKPaint { Color = b.Color, StrokeWidth = stroke, Style = SKPaintStyle.Stroke, IsAntialias = true, PathEffect = b.Dashed ? dash : null })
                        using (var chip = new SKPaint { Color = b.Color.WithAlpha(235), Style = SKPaintStyle.Fill, IsAntialias = true })
                        using (var text = new SKPaint { Color = Luminance(b.Color) > 0.55 ? SKColors.Black : SKColors.White, IsAntialias = true })
                        {
                            canvas.DrawRoundRect(new SKRect(x1, y1, x2, y2), stroke, stroke, box);
                            if (!string.IsNullOrWhiteSpace(b.Label))
                            {
                                // The chip sits above the box; when that spot is already taken by another chip
                                // it moves inside the box's top edge, then below the box, then down a notch.
                                float chipH = fontSize * 1.45f;
                                float chipW = font.MeasureText(b.Label) + fontSize * 0.7f;
                                float lx = Math.Max(0, Math.Min(x1, w - chipW));   // keep the chip on the picture near the right edge
                                var candidates = new[] { y1 - chipH - 2, y1 + stroke + 2, y2 + 2, y1 + chipH + stroke + 4 };
                                float ly = candidates[0];
                                foreach (float cy in candidates)
                                {
                                    if (cy < 0 || cy + chipH > h) continue;
                                    var rect = new SKRect(lx, cy, lx + chipW, cy + chipH);
                                    if (!placedChips.Any(p => p.IntersectsWith(rect))) { ly = cy; break; }
                                }
                                if (ly < 0) ly = Math.Min(h - chipH, y2 + 2);
                                placedChips.Add(new SKRect(lx, ly, lx + chipW, ly + chipH));
                                DrawChip(canvas, b.Label, lx, ly, font, chip, text);
                            }
                        }
                    }
                }
                return EncodeJpeg(bmp, 85);
            }
        }

        private static double Luminance(SKColor c)
        {
            return (0.299 * c.Red + 0.587 * c.Green + 0.114 * c.Blue) / 255.0;
        }

        private static void DrawChip(SKCanvas canvas, string label, float x, float y, SKFont font, SKPaint chip, SKPaint text)
        {
            float pad = font.Size * 0.35f;
            float width = font.MeasureText(label) + pad * 2;
            float height = font.Size * 1.45f;
            canvas.DrawRoundRect(new SKRect(x, y, x + width, y + height), 3, 3, chip);
            canvas.DrawText(label, x + pad, y + font.Size * 1.05f, SKTextAlign.Left, font, text);
        }

        private static float Clamp(float v, float min, float max)
        {
            return v < min ? min : (v > max ? max : v);
        }
    }
}
