namespace LVDStageBuilder
{
    public static class ToolbarLabel
    {
        public const int Size = 38;
        public static byte[] Mask()
        {
            // Native KSP launcher buttons accept textures. Render a legible LVD label.
            var letters = new[] {
                new[] { "10000", "10000", "10000", "10000", "10000", "10000", "11111" },
                new[] { "10001", "10001", "10001", "10001", "10001", "01010", "00100" },
                new[] { "11110", "10001", "10001", "10001", "10001", "10001", "11110" }
            };
            var mask = new byte[Size * Size];
            for (int letter = 0; letter < letters.Length; letter++)
                for (int row = 0; row < 7; row++)
                    for (int column = 0; column < 5; column++)
                        if (letters[letter][row][column] == '1')
                            for (int dy = 0; dy < 2; dy++)
                                for (int dx = 0; dx < 2; dx++)
                                {
                                    var x = 2 + letter * 12 + column * 2 + dx;
                                    var y = 12 + (6 - row) * 2 + dy;
                                    mask[y * Size + x] = 255;
                                }
            return mask;
        }
    }
}
