namespace HB.WatermarkCheck.Editor
{
    /// <summary>어두운 배경에 합성한 밝기 그림. 윗줄부터 담는다.</summary>
    internal sealed class LuminanceImage
    {
        // 표시는 흰색 반투명이라 어두운 배경에서 드러난다. 투명한 픽셀에 남은 색은 화면에 안 보이므로 합성해서 없앤다
        public const int Backdrop = 30;

        public readonly int Width;
        public readonly int Height;
        public readonly byte[] Pixels;

        public LuminanceImage(int width, int height)
        {
            Width = width;
            Height = height;
            Pixels = new byte[width * height];
        }

        public static byte Blend(int r, int g, int b, int a)
        {
            int value = (r * 299 + g * 587 + b * 114) / 1000;
            return (byte)((value * a + Backdrop * (255 - a)) / 255);
        }
    }
}
