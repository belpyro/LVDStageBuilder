using System;

namespace LVDStageBuilder
{
    public struct WindowBox
    {
        public float X, Y, Width, Height;
        public WindowBox(float x, float y, float width, float height)
        { X = x; Y = y; Width = width; Height = height; }
        public float Right => X + Width;
        public float Bottom => Y + Height;
    }

    public sealed class WindowAreas
    {
        public WindowBox Header, Stages, Content, Footer, ResizeGrip, TitleDrag;
    }

    public static class WindowGeometry
    {
        public const float MinimumWidth = 640;
        public const float MinimumHeight = 440;
        public const float ScreenMargin = 10;
        public const float GripSize = 22;

        private static float Clamp(float value, float low, float high) => Math.Max(low, Math.Min(high, value));
        public static WindowBox Fit(WindowBox value, float screenWidth, float screenHeight)
        {
            var maximumWidth = Math.Max(1, screenWidth - 2 * ScreenMargin);
            var maximumHeight = Math.Max(1, screenHeight - 2 * ScreenMargin);
            value.Width = Clamp(value.Width, Math.Min(MinimumWidth, maximumWidth), maximumWidth);
            value.Height = Clamp(value.Height, Math.Min(MinimumHeight, maximumHeight), maximumHeight);
            value.X = Clamp(value.X, ScreenMargin, Math.Max(ScreenMargin, screenWidth - ScreenMargin - value.Width));
            value.Y = Clamp(value.Y, ScreenMargin, Math.Max(ScreenMargin, screenHeight - ScreenMargin - value.Height));
            return value;
        }
        public static WindowBox Resize(WindowBox start, float deltaX, float deltaY, float screenWidth, float screenHeight)
        {
            start = Fit(start, screenWidth, screenHeight);
            var maximumWidth = Math.Max(1, screenWidth - ScreenMargin - start.X);
            var maximumHeight = Math.Max(1, screenHeight - ScreenMargin - start.Y);
            start.Width = Clamp(start.Width + deltaX, Math.Min(MinimumWidth, maximumWidth), maximumWidth);
            start.Height = Clamp(start.Height + deltaY, Math.Min(MinimumHeight, maximumHeight), maximumHeight);
            return start;
        }
        public static WindowAreas Areas(float width, float height, float measuredFooterHeight)
        {
            const float padding = 12, gap = 10, headerTop = 32, headerHeight = 30;
            var footerHeight = Clamp(measuredFooterHeight, 22, Math.Min(96, height * .2f));
            var bodyTop = headerTop + headerHeight + gap;
            var footerTop = height - GripSize - padding - footerHeight;
            var bodyHeight = Math.Max(1, footerTop - gap - bodyTop);
            var sideWidth = Math.Min(250, Math.Max(165, width * .25f));
            var contentLeft = padding + sideWidth + gap;
            return new WindowAreas {
                Header = new WindowBox(padding, headerTop, width - 2 * padding, headerHeight),
                Stages = new WindowBox(padding, bodyTop, sideWidth, bodyHeight),
                Content = new WindowBox(contentLeft, bodyTop, Math.Max(1, width - contentLeft - padding), bodyHeight),
                Footer = new WindowBox(padding, footerTop, width - 2 * padding, footerHeight),
                ResizeGrip = new WindowBox(width - GripSize - 2, height - GripSize - 2, GripSize, GripSize),
                TitleDrag = new WindowBox(0, 0, width, 26)
            };
        }
    }
}
