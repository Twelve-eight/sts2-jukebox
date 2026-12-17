using Godot;

namespace SpireJukebox.UI;

/// <summary>
/// Procedurally generates crisp 2x-supersampled anti-aliased ImageTextures for the vintage
/// Slay the Spire phonograph/turntable icon without any external .pck dependency:
///   1. Dark slate & antique gold turntable plinth base
///   2. Independently spinning black vinyl disc with micro-grooves, diagonal specular sheen & crimson-gold center label
///   3. Brushed antique gold tonearm & stylus headshell overlay
/// </summary>
internal static class VinylIconFactory
{
    public sealed record JukeboxIconTextures(
        ImageTexture PlinthBase,
        ImageTexture VinylDisc,
        ImageTexture TonearmOverlay,
        ImageTexture MiniVinylDisc);

    public static JukeboxIconTextures CreateAll()
    {
        return new JukeboxIconTextures(
            PlinthBase: GeneratePlinth(96),
            VinylDisc: GenerateVinylDisc(96),
            TonearmOverlay: GenerateTonearm(96),
            MiniVinylDisc: GenerateVinylDisc(44));
    }

    private static ImageTexture GeneratePlinth(int size)
    {
        return RenderSupersampled(size, (u, v) =>
        {
            // Rounded square SDF centered at (0.5, 0.5)
            float x = MathF.Abs(u - 0.5f);
            float y = MathF.Abs(v - 0.5f);
            float half = 0.45f;
            float corner = 0.13f;
            float qx = MathF.Max(x - (half - corner), 0f);
            float qy = MathF.Max(y - (half - corner), 0f);
            float sdf = MathF.Sqrt(qx * qx + qy * qy) - corner;

            if (sdf > 0.015f)
                return new Color(0, 0, 0, 0);

            float outerAlpha = SmoothStep(0.012f, -0.008f, sdf);

            // Subtle soft outer drop shadow rim
            if (sdf > 0f)
                return new Color(0f, 0f, 0f, outerAlpha * 0.45f);

            // Base dark slate gradient with subtle bevel lighting from top-left
            float grad = (0.5f - v) * 0.055f + (0.5f - u) * 0.03f;
            float r = 0.105f + grad;
            float g = 0.114f + grad;
            float b = 0.128f + grad;

            // Antique gold outer trim frame (-0.032 <= sdf <= 0)
            if (sdf > -0.036f)
            {
                float bevel = 0.85f + 0.25f * ((0.5f - v) + (0.5f - u));
                r = 0.78f * bevel;
                g = 0.65f * bevel;
                b = 0.39f * bevel;
            }
            else if (sdf > -0.052f)
            {
                // Dark inner recessed groove next to gold frame
                r *= 0.62f;
                g *= 0.62f;
                b *= 0.65f;
            }

            // Recessed circular platter well centered slightly left-down (0.47, 0.52)
            float pdx = u - 0.47f;
            float pdy = v - 0.52f;
            float pDist = MathF.Sqrt(pdx * pdx + pdy * pdy);
            if (pDist < 0.395f && pDist > 0.365f)
            {
                // Subtle bronze platter rim
                float rimT = 1f - MathF.Abs(pDist - 0.380f) / 0.015f;
                r = Lerp(r, 0.48f, rimT * 0.65f);
                g = Lerp(g, 0.40f, rimT * 0.65f);
                b = Lerp(b, 0.25f, rimT * 0.65f);
            }
            else if (pDist <= 0.365f)
            {
                r *= 0.72f;
                g *= 0.72f;
                b *= 0.74f;
            }

            // Four subtle antique brass corner studs
            float studDx = MathF.Abs(u - 0.5f) - 0.365f;
            float studDy = MathF.Abs(v - 0.5f) - 0.365f;
            float studDist = MathF.Sqrt(studDx * studDx + studDy * studDy);
            if (studDist < 0.024f)
            {
                float sT = SmoothStep(0.024f, 0.010f, studDist);
                r = Lerp(r, 0.86f, sT);
                g = Lerp(g, 0.73f, sT);
                b = Lerp(b, 0.45f, sT);
            }

            return new Color(Math.Clamp(r, 0f, 1f), Math.Clamp(g, 0f, 1f), Math.Clamp(b, 0f, 1f), outerAlpha * 0.97f);
        });
    }

    private static ImageTexture GenerateVinylDisc(int size)
    {
        return RenderSupersampled(size, (u, v) =>
        {
            float dx = u - 0.5f;
            float dy = v - 0.5f;
            float dist = MathF.Sqrt(dx * dx + dy * dy);
            float maxR = 0.455f;

            if (dist > maxR + 0.015f)
                return new Color(0, 0, 0, 0);

            float alpha = SmoothStep(maxR + 0.010f, maxR - 0.008f, dist);

            // Center spindle hole
            if (dist < 0.036f)
            {
                float holeRim = SmoothStep(0.022f, 0.036f, dist);
                return new Color(0.84f * holeRim, 0.72f * holeRim, 0.44f * holeRim, alpha);
            }

            // Center record label (deep burgundy-amber with antique gold border ring)
            if (dist < 0.165f)
            {
                if (dist > 0.145f)
                {
                    return new Color(0.84f, 0.70f, 0.41f, alpha);
                }

                // Subtle rotating crescent marker on label so spin is obvious even at small size
                float angle = MathF.Atan2(dy, dx);
                float labelSheen = 0.5f + 0.5f * MathF.Cos(angle - 0.8f);
                float lr = 0.46f + 0.24f * labelSheen;
                float lg = 0.20f + 0.15f * labelSheen;
                float lb = 0.14f + 0.06f * labelSheen;

                // Delicate inner gold ring
                if (MathF.Abs(dist - 0.095f) < 0.009f)
                {
                    lr = 0.85f;
                    lg = 0.72f;
                    lb = 0.43f;
                }

                return new Color(lr, lg, lb, alpha);
            }

            // Jet black vinyl surface with concentric grooves + diagonal specular sheen
            float grooves = 0.5f + 0.5f * MathF.Sin(dist * 175f);
            float baseShade = 0.058f + grooves * 0.028f;

            // Diagonal double-sided specular highlight (makes spinning visually unmistakable!)
            float theta = MathF.Atan2(dy, dx);
            float sheenA = MathF.Pow(MathF.Max(0f, MathF.Cos(theta - 0.65f)), 10f);
            float sheenB = MathF.Pow(MathF.Max(0f, MathF.Cos(theta - 0.65f + MathF.PI)), 10f);
            float sheen = (sheenA * 0.24f + sheenB * 0.15f) * SmoothStep(0.16f, 0.24f, dist) * SmoothStep(maxR, 0.34f, dist);

            // Subtle warm gold rim highlight on vinyl edge
            float edgeRim = SmoothStep(maxR - 0.022f, maxR - 0.004f, dist) * 0.22f;

            float vr = baseShade + sheen * 1.05f + edgeRim * 0.90f;
            float vg = baseShade + sheen * 0.94f + edgeRim * 0.76f;
            float vb = baseShade * 1.10f + sheen * 0.72f + edgeRim * 0.48f;

            return new Color(Math.Clamp(vr, 0f, 1f), Math.Clamp(vg, 0f, 1f), Math.Clamp(vb, 0f, 1f), alpha);
        });
    }

    private static ImageTexture GenerateTonearm(int size)
    {
        // Pivot sits at (0.81, 0.20) in UV space; arm bends via (0.79, 0.52) down to headshell at (0.64, 0.69)
        Vector2 pivot = new(0.81f, 0.20f);
        Vector2 elbow = new(0.79f, 0.50f);
        Vector2 tip = new(0.65f, 0.68f);

        return RenderSupersampled(size, (u, v) =>
        {
            Vector2 p = new(u, v);

            // 1. Arm rod segments (soft shadow + metallic antique gold)
            float dArm1 = DistanceToSegment(p, pivot, elbow);
            float dArm2 = DistanceToSegment(p, elbow, tip);
            float dArm = MathF.Min(dArm1, dArm2);

            float dArmShadow = MathF.Min(
                DistanceToSegment(p - new Vector2(0.014f, 0.016f), pivot, elbow),
                DistanceToSegment(p - new Vector2(0.014f, 0.016f), elbow, tip));

            // 2. Pivot gimbal housing
            float dPivot = p.DistanceTo(pivot);

            // 3. Headshell cartridge at tip
            Vector2 headDir = (tip - elbow).Normalized();
            Vector2 headEnd = tip + headDir * 0.075f;
            float dHead = DistanceToSegment(p, tip, headEnd);

            Color col = new(0, 0, 0, 0);

            // Drop shadow under arm
            if (dArmShadow < 0.036f)
            {
                float sa = SmoothStep(0.036f, 0.016f, dArmShadow) * 0.45f;
                col = new Color(0f, 0f, 0f, sa);
            }

            // Gold tonearm tube
            if (dArm < 0.023f)
            {
                float a = SmoothStep(0.023f, 0.013f, dArm);
                float shine = 1.0f - (dArm / 0.023f) * 0.35f;
                Color gold = new(0.88f * shine, 0.75f * shine, 0.47f * shine, a);
                col = BlendOver(col, gold);
            }

            // Headshell + stylus tip
            if (dHead < 0.034f)
            {
                float a = SmoothStep(0.034f, 0.022f, dHead);
                Color shell = new(0.76f, 0.62f, 0.35f, a);
                col = BlendOver(col, shell);
            }

            // Glowing ivory/gold needle jewel at very tip
            float dNeedle = p.DistanceTo(headEnd);
            if (dNeedle < 0.020f)
            {
                float a = SmoothStep(0.020f, 0.008f, dNeedle);
                col = BlendOver(col, new Color(0.98f, 0.92f, 0.72f, a));
            }

            // Pivot gimbal base
            if (dPivot < 0.072f)
            {
                float a = SmoothStep(0.072f, 0.058f, dPivot);
                Color gimbal = dPivot < 0.030f
                    ? new Color(0.92f, 0.80f, 0.52f, a)
                    : dPivot < 0.052f
                        ? new Color(0.24f, 0.22f, 0.19f, a)
                        : new Color(0.78f, 0.65f, 0.39f, a);
                col = BlendOver(col, gimbal);
            }

            return col;
        });
    }

    private static ImageTexture RenderSupersampled(int size, Func<float, float, Color> sample)
    {
        var img = Image.CreateEmpty(size, size, false, Image.Format.Rgba8);
        float inv = 1.0f / size;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                // 2x2 subpixel supersampling
                Color c00 = sample((x + 0.25f) * inv, (y + 0.25f) * inv);
                Color c10 = sample((x + 0.75f) * inv, (y + 0.25f) * inv);
                Color c01 = sample((x + 0.25f) * inv, (y + 0.75f) * inv);
                Color c11 = sample((x + 0.75f) * inv, (y + 0.75f) * inv);

                float a = (c00.A + c10.A + c01.A + c11.A) * 0.25f;
                if (a <= 0.001f)
                {
                    img.SetPixel(x, y, new Color(0, 0, 0, 0));
                    continue;
                }

                // Premultiplied alpha average prevents dark halos on antialiased edges
                float r = (c00.R * c00.A + c10.R * c10.A + c01.R * c01.A + c11.R * c11.A) * 0.25f / a;
                float g = (c00.G * c00.A + c10.G * c10.A + c01.G * c01.A + c11.G * c11.A) * 0.25f / a;
                float b = (c00.B * c00.A + c10.B * c10.A + c01.B * c01.A + c11.B * c11.A) * 0.25f / a;
                img.SetPixel(x, y, new Color(Math.Clamp(r, 0f, 1f), Math.Clamp(g, 0f, 1f), Math.Clamp(b, 0f, 1f), Math.Clamp(a, 0f, 1f)));
            }
        }

        return ImageTexture.CreateFromImage(img);
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float lenSq = ab.LengthSquared();
        if (lenSq <= 1e-6f)
            return p.DistanceTo(a);
        float t = Math.Clamp((p - a).Dot(ab) / lenSq, 0f, 1f);
        return p.DistanceTo(a + ab * t);
    }

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        float t = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;

    private static Color BlendOver(Color dst, Color src)
    {
        float outA = src.A + dst.A * (1f - src.A);
        if (outA <= 0.0001f)
            return new Color(0, 0, 0, 0);
        float r = (src.R * src.A + dst.R * dst.A * (1f - src.A)) / outA;
        float g = (src.G * src.A + dst.G * dst.A * (1f - src.A)) / outA;
        float b = (src.B * src.A + dst.B * dst.A * (1f - src.A)) / outA;
        return new Color(r, g, b, outA);
    }
}
