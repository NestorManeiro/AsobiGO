namespace AsobiGO;

// Filtros de imagen, sobre píxeles RGBA de 32 bits.
static class Scaler
{
    // Repite cada píxel k veces. Al ajustarlo luego a la ventana, todos miden lo mismo.
    public static void Repeat(uint[] src, int w, int h, uint[] dst, int k)
    {
        int row = w * k;
        for (int y = 0; y < h; ++y)
        {
            int at = y * k * row;
            for (int x = 0; x < w; ++x) dst.AsSpan(at + x * k, k).Fill(src[y * w + x]);
            for (int i = 1; i < k; ++i) Array.Copy(dst, at, dst, at + i * row, row);
        }
    }

    static bool Near(uint a, uint b)
    {
        if (a == b) return true;
        int r = (int)(a & 255) - (int)(b & 255), g = (int)(a >> 8 & 255) - (int)(b >> 8 & 255), l = (int)(a >> 16 & 255) - (int)(b >> 16 & 255);
        return Math.Abs(r) * 2 + Math.Abs(g) * 3 + Math.Abs(l) < 90;
    }

    // Duplica el tamaño redondeando las esquinas en escalera (Scale2x con tolerancia de color).
    public static void Smooth2x(uint[] src, int w, int h, uint[] dst)
    {
        for (int y = 0; y < h; ++y)
            for (int x = 0; x < w; ++x)
            {
                int i = y * w + x, o = y * 4 * w + x * 2;
                uint p = src[i], up = y > 0 ? src[i - w] : p, down = y < h - 1 ? src[i + w] : p, left = x > 0 ? src[i - 1] : p, right = x < w - 1 ? src[i + 1] : p;
                uint a = p, b = p, c = p, d = p;
                if (!Near(up, down) && !Near(left, right))
                {
                    if (Near(left, up)) a = up;
                    if (Near(up, right)) b = up;
                    if (Near(left, down)) c = down;
                    if (Near(down, right)) d = down;
                }
                dst[o] = a; dst[o + 1] = b; dst[o + 2 * w] = c; dst[o + 2 * w + 1] = d;
            }
    }
}
