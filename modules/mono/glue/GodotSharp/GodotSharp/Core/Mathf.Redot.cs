// C# port of the monotonic cubic, sigmoid and remap_default helpers in Redot Engine core/math/math_funcs.h (https://github.com/Redot-Engine/redot-engine@82c6c949656f8af31a37e0381048beb381fcbb27, MIT; see COPYRIGHT.txt and thirdparty/LICENSE.godot-redot.txt).
using System;

namespace Godot
{
    public static partial class Mathf
    {
        /// <summary>Interpolates using Redot monotonic cubic tangents.</summary>
        public static float MonotonicCubicInterpolate(float from, float to, float pre, float post, float weight)
        {
            float d0 = from - pre;
            float d1 = to - from;
            float d2 = post - to;

            float m1 = 0.0f;
            float m2 = 0.0f;

            if (!IsZeroApprox(d1))
            {
                m1 = (d0 + d1) * (float)0.5f;
                m2 = (d1 + d2) * (float)0.5f;

                if (m1 * d1 <= 0.0f)
                {
                    m1 = 0.0f;
                }
                if (m2 * d1 <= 0.0f)
                {
                    m2 = 0.0f;
                }

                float a = m1 / d1;
                float b = m2 / d1;

                float h = Sqrt(a * a + b * b);

                if (h > (float)3.0f)
                {
                    float scale_factor = (float)3.0f / h;
                    m1 *= scale_factor;
                    m2 *= scale_factor;
                }
            }

            float t2 = weight * weight;
            float t3 = t2 * weight;

            float h00 = 2 * t3 - 3 * t2 + 1;
            float h10 = t3 - 2 * t2 + weight;
            float h01 = -2 * t3 + 3 * t2;
            float h11 = t3 - t2;

            return (
                    h00 * from +
                    h10 * m1 +
                    h01 * to +
                    h11 * m2);
        }

        /// <summary>Interpolates using Redot monotonic cubic tangents.</summary>
        public static float MonotonicCubicInterpolateInTime(float from, float to, float pre, float post, float weight, float toT, float preT, float postT)
        {
            if (IsZeroApprox(toT))
            {
                return (from + to) * (float)0.5f;
            }

            float t_from = (float)0;
            float t_to = toT;
            float t_pre = preT;
            float t_post = postT;

            float t = weight * t_to;

            float h0 = t_from - t_pre;
            float h1 = t_to - t_from;
            float h2 = t_post - t_to;

            float d0 = IsZeroApprox(h0) ? (float)0 : (from - pre) / h0;
            float d1 = (to - from) / h1;
            float d2 = IsZeroApprox(h2) ? (float)0 : (post - to) / h2;

            // Fritsch–Carlson monotonic tangents
            static float Tangent(float a, float b, float ha, float hb)
            {
                if (a * b <= (float)0)
                {
                    return (float)0;
                }

                float w1 = (float)2 * hb + ha;
                float w2 = hb + (float)2 * ha;

                return (w1 + w2) / (w1 / a + w2 / b);
            }

            float m1 = Tangent(d0, d1, h0, h1);
            float m2 = Tangent(d1, d2, h1, h2);

            float s = t / h1;

            float s2 = s * s;
            float s3 = s2 * s;

            // Hermite basis
            float h00 = (float)2 * s3 - (float)3 * s2 + (float)1;
            float h10 = s3 - (float)2 * s2 + s;
            float h01 = -(float)2 * s3 + (float)3 * s2;
            float h11 = s3 - s2;

            return h00 * from +
                    h10 * h1 * m1 +
                    h01 * to +
                    h11 * h1 * m2;
        }

        /// <summary>Interpolates angles using monotonic cubic tangents.</summary>
        public static float MonotonicCubicInterpolateAngle(float from, float to, float pre, float post, float weight)
        {
            float fromRot = from % MathF.Tau;

            float preDiff = (pre - fromRot) % MathF.Tau;
            float preRot = fromRot + (2.0f * preDiff) % MathF.Tau - preDiff;

            float toDiff = (to - fromRot) % MathF.Tau;
            float toRot = fromRot + (2.0f * toDiff) % MathF.Tau - toDiff;

            float postDiff = (post - toRot) % MathF.Tau;
            float postRot = toRot + (2.0f * postDiff) % MathF.Tau - postDiff;

            return MonotonicCubicInterpolate(fromRot, toRot, preRot, postRot, weight);
        }

        /// <summary>Interpolates angles using monotonic cubic tangents.</summary>
        public static float MonotonicCubicInterpolateAngleInTime(float from, float to, float pre, float post, float weight, float toT, float preT, float postT)
        {
            float fromRot = from % MathF.Tau;

            float preDiff = (pre - fromRot) % MathF.Tau;
            float preRot = fromRot + (2.0f * preDiff) % MathF.Tau - preDiff;

            float toDiff = (to - fromRot) % MathF.Tau;
            float toRot = fromRot + (2.0f * toDiff) % MathF.Tau - toDiff;

            float postDiff = (post - toRot) % MathF.Tau;
            float postRot = toRot + (2.0f * postDiff) % MathF.Tau - postDiff;

            return MonotonicCubicInterpolateInTime(fromRot, toRot, preRot, postRot, weight, toT, preT, postT);
        }

        /// <summary>Evaluates the Redot sigmoid function.</summary>
        public static float Sigmoid(float x) => SigmoidAffine(x, 1, 0);

        /// <summary>Evaluates the Redot sigmoid function.</summary>
        public static float SigmoidApprox(float x) => SigmoidAffineApprox(x, 1, 0);

        /// <summary>Evaluates the Redot sigmoid function.</summary>
        public static float SigmoidAffine(float x, float amplitude, float yTranslation) => amplitude / (1 + Exp(-x)) + yTranslation;

        /// <summary>Evaluates the Redot sigmoid function.</summary>
        public static float SigmoidAffineApprox(float x, float amplitude, float yTranslation) => amplitude * ((float)0.5 + x / (4 + Abs(x))) + yTranslation;

        /// <summary>Remaps a value, returning the default when the result is not finite.</summary>
        public static float RemapDefault(float value, float inFrom, float inTo, float outFrom, float outTo, float defaultValue)
        {
            float result = Remap(value, inFrom, inTo, outFrom, outTo);
            return IsFinite(result) ? result : defaultValue;
        }

        /// <summary>Interpolates using Redot monotonic cubic tangents.</summary>
        public static double MonotonicCubicInterpolate(double from, double to, double pre, double post, double weight)
        {
            double d0 = from - pre;
            double d1 = to - from;
            double d2 = post - to;

            double m1 = 0.0;
            double m2 = 0.0;

            if (!IsZeroApprox(d1))
            {
                m1 = (d0 + d1) * (double)0.5;
                m2 = (d1 + d2) * (double)0.5;

                if (m1 * d1 <= 0.0)
                {
                    m1 = 0.0;
                }
                if (m2 * d1 <= 0.0)
                {
                    m2 = 0.0;
                }

                double a = m1 / d1;
                double b = m2 / d1;

                double h = Sqrt(a * a + b * b);

                if (h > (double)3.0)
                {
                    double scale_factor = (double)3.0 / h;
                    m1 *= scale_factor;
                    m2 *= scale_factor;
                }
            }

            double t2 = weight * weight;
            double t3 = t2 * weight;

            double h00 = 2 * t3 - 3 * t2 + 1;
            double h10 = t3 - 2 * t2 + weight;
            double h01 = -2 * t3 + 3 * t2;
            double h11 = t3 - t2;

            return (
                    h00 * from +
                    h10 * m1 +
                    h01 * to +
                    h11 * m2);
        }

        /// <summary>Interpolates using Redot monotonic cubic tangents.</summary>
        public static double MonotonicCubicInterpolateInTime(double from, double to, double pre, double post, double weight, double toT, double preT, double postT)
        {
            if (IsZeroApprox(toT))
            {
                return (from + to) * (double)0.5;
            }

            double t_from = (double)0;
            double t_to = toT;
            double t_pre = preT;
            double t_post = postT;

            double t = weight * t_to;

            double h0 = t_from - t_pre;
            double h1 = t_to - t_from;
            double h2 = t_post - t_to;

            double d0 = IsZeroApprox(h0) ? (double)0 : (from - pre) / h0;
            double d1 = (to - from) / h1;
            double d2 = IsZeroApprox(h2) ? (double)0 : (post - to) / h2;

            // Fritsch–Carlson monotonic tangents
            static double Tangent(double a, double b, double ha, double hb)
            {
                if (a * b <= (double)0)
                {
                    return (double)0;
                }

                double w1 = (double)2 * hb + ha;
                double w2 = hb + (double)2 * ha;

                return (w1 + w2) / (w1 / a + w2 / b);
            }

            double m1 = Tangent(d0, d1, h0, h1);
            double m2 = Tangent(d1, d2, h1, h2);

            double s = t / h1;

            double s2 = s * s;
            double s3 = s2 * s;

            // Hermite basis
            double h00 = (double)2 * s3 - (double)3 * s2 + (double)1;
            double h10 = s3 - (double)2 * s2 + s;
            double h01 = -(double)2 * s3 + (double)3 * s2;
            double h11 = s3 - s2;

            return h00 * from +
                    h10 * h1 * m1 +
                    h01 * to +
                    h11 * h1 * m2;
        }

        /// <summary>Interpolates angles using monotonic cubic tangents.</summary>
        public static double MonotonicCubicInterpolateAngle(double from, double to, double pre, double post, double weight)
        {
            double fromRot = from % Math.Tau;

            double preDiff = (pre - fromRot) % Math.Tau;
            double preRot = fromRot + (2.0 * preDiff) % Math.Tau - preDiff;

            double toDiff = (to - fromRot) % Math.Tau;
            double toRot = fromRot + (2.0 * toDiff) % Math.Tau - toDiff;

            double postDiff = (post - toRot) % Math.Tau;
            double postRot = toRot + (2.0 * postDiff) % Math.Tau - postDiff;

            return MonotonicCubicInterpolate(fromRot, toRot, preRot, postRot, weight);
        }

        /// <summary>Interpolates angles using monotonic cubic tangents.</summary>
        public static double MonotonicCubicInterpolateAngleInTime(double from, double to, double pre, double post, double weight, double toT, double preT, double postT)
        {
            double fromRot = from % Math.Tau;

            double preDiff = (pre - fromRot) % Math.Tau;
            double preRot = fromRot + (2.0 * preDiff) % Math.Tau - preDiff;

            double toDiff = (to - fromRot) % Math.Tau;
            double toRot = fromRot + (2.0 * toDiff) % Math.Tau - toDiff;

            double postDiff = (post - toRot) % Math.Tau;
            double postRot = toRot + (2.0 * postDiff) % Math.Tau - postDiff;

            return MonotonicCubicInterpolateInTime(fromRot, toRot, preRot, postRot, weight, toT, preT, postT);
        }

        /// <summary>Evaluates the Redot sigmoid function.</summary>
        public static double Sigmoid(double x) => SigmoidAffine(x, 1, 0);

        /// <summary>Evaluates the Redot sigmoid function.</summary>
        public static double SigmoidApprox(double x) => SigmoidAffineApprox(x, 1, 0);

        /// <summary>Evaluates the Redot sigmoid function.</summary>
        public static double SigmoidAffine(double x, double amplitude, double yTranslation) => amplitude / (1 + Exp(-x)) + yTranslation;

        /// <summary>Evaluates the Redot sigmoid function.</summary>
        public static double SigmoidAffineApprox(double x, double amplitude, double yTranslation) => amplitude * ((double)0.5 + x / (4 + Abs(x))) + yTranslation;

        /// <summary>Remaps a value, returning the default when the result is not finite.</summary>
        public static double RemapDefault(double value, double inFrom, double inTo, double outFrom, double outTo, double defaultValue)
        {
            double result = Remap(value, inFrom, inTo, outFrom, outTo);
            return IsFinite(result) ? result : defaultValue;
        }

    }
}
