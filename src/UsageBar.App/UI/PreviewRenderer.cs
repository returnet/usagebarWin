using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using UsageBar.App.Tray;
using UsageBar.Core.Logic;
using UsageBar.Core.Models;
using UsageBar.Core.SystemUtil;

namespace UsageBar.App.UI
{
    public static class PreviewRenderer
    {
        public static void RenderAll(string outDir, string usageJsonPath)
        {
            Directory.CreateDirectory(outDir);

            ValidatedCacheResult cache;
            if (!string.IsNullOrEmpty(usageJsonPath) && File.Exists(usageJsonPath))
            {
                byte[] bytes = File.ReadAllBytes(usageJsonPath);
                cache = SummaryLogic.ValidatedCache(bytes);
            }
            else
            {
                cache = BuildSyntheticCache();
            }

            string[][] combos = new[]
            {
                new[] { "menu-light-en.png", "en", "light" },
                new[] { "menu-dark-en.png", "en", "dark" },
                new[] { "menu-light-ko.png", "ko", "light" },
                new[] { "menu-dark-ko.png", "ko", "dark" }
            };

            for (int i = 0; i < combos.Length; i++)
            {
                string file = combos[i][0];
                string lang = combos[i][1];
                bool dark = combos[i][2] == "dark";
                RenderMenuPng(Path.Combine(outDir, file), cache, lang, dark);
            }

            TrayIconRenderer.RenderIconSheet(Path.Combine(outDir, "icons.png"));
        }

        public static void RenderMenuPng(string outPath, ValidatedCacheResult cache, string lang, bool dark)
        {
            AppSettings settings = new AppSettings { IconStyle = "lowest", Language = lang };

            FlyoutWindow.RenderSnapshot snapshot = new FlyoutWindow.RenderSnapshot();
            snapshot.AllRows = cache.Rows;
            snapshot.AbsentAgents = cache.AbsentAgents;
            snapshot.UpdatedEpoch = cache.Updated;
            snapshot.WallNow = cache.Updated;
            snapshot.Settings = settings;
            snapshot.Dark = dark;
            snapshot.Language = lang;

            FrameworkElement card = FlyoutWindow.BuildMenuCard(snapshot, null, true);
            card.Measure(new Size(FlyoutWindow.CardWidth, double.PositiveInfinity));
            Size desired = card.DesiredSize;
            int w = (int)Math.Ceiling(FlyoutWindow.CardWidth);
            int h = (int)Math.Ceiling(desired.Height);
            card.Arrange(new Rect(0, 0, w, h));
            card.UpdateLayout();

            int scale = 2;
            RenderTargetBitmap rtb = new RenderTargetBitmap(w * scale, h * scale, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            rtb.Render(card);

            PngBitmapEncoder encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(rtb));
            using (FileStream fs = File.Create(outPath))
            {
                encoder.Save(fs);
            }
        }

        public static ValidatedCacheResult BuildSyntheticCache()
        {
            double nowE = RowModel.IsoToEpoch("2026-12-30T00:54:00Z").Value;
            Func<string, string, double, double, UsageRow> row = (group, label, used, resetIn) =>
                RowModel.MakeRowNumeric(group, label, used, nowE + resetIn, nowE, nowE);
            Action<UsageRow, string, int, double, double> cost = (r, plan, days, api, subscription) =>
            {
                r.Plan = plan;
                r.PeriodStart = nowE - days * 86400;
                r.ApiUsd = api;
                r.SubscriptionUsd = subscription;
                r.LowerBound = false;
                r.Calculating = false;
            };

            UsageRow c5 = row("Claude", "5h", 28, 2 * 3600 + 22 * 60);
            cost(c5, "Pro", 2, 86.40, 2.07);
            UsageRow c7 = row("Claude", "7d", 36, 18 * 3600);
            UsageRow x7 = row("Codex", "7d", 58, 4 * 3600 + 48 * 60);
            cost(x7, "Plus", 4, 48.20, 2.67);
            UsageRow aG5 = row("agy Gemini", "5h", 9, 3 * 3600 + 58 * 60);
            cost(aG5, "AI Pro", 2, 22.15, 1.33);
            UsageRow aG7 = row("agy Gemini", "7d", 17, 32 * 3600);
            UsageRow aC5 = row("agy Claude/GPT", "5h", 12, 3 * 3600 + 4 * 60);
            UsageRow aC7 = row("agy Claude/GPT", "7d", 22, 24 * 3600);

            ValidatedCacheResult res = new ValidatedCacheResult();
            res.Updated = nowE;
            res.AbsentAgents = new List<string>();
            res.Rows = new List<UsageRow> { c5, c7, x7, aG5, aG7, aC5, aC7 };
            return res;
        }
    }
}
