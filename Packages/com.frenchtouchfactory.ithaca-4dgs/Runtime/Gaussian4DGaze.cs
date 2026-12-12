// SPDX-License-Identifier: MIT
// Copyright (c) 2026 French Touch Factory / ITHACA
//
// « Look at camera » (06/12/2026), same rig as the ITHACA JS player (render/gaze.js) : the performer's head, neck and
// upper chest turn towards the viewer's camera, arms carried by the chest. Driven by the 4D skeleton of the render
// (ithaca-squelette v1, final/squelette/squelette.json : 17 COCO joints per frame in model space, « up », and
// « gaze.point », the point the performer was looking at during the capture ; « gaze.usable » false when he was not
// looking at a fixed point : no rig then).
//   - per frame (Step, CPU) : rotation from « eyes → reference gaze » to « eyes → camera », followed fully up to 60°
//     around the vertical then easing towards 95°, 20° then 30° up/down, eased back to the captured pose between 135°
//     and 170°, damped (0.25 s),
//     × intensity ; split chest 20 % → neck 30 % → head 50 % (the head turns by the full amount) ;
//   - per gaussian (Splat4DUtilities.compute, GazeApply) : soft assignment to the bones of the current frame, cascade
//     head → neck → chest on the centre AND the covariance ; the SH view direction is turned back.
// Values (_Gz, 22 × float4, model space) : 0 (on, τ, reach, height) ; 1–3 quaternions chest, neck, head (x y z w) ;
// 4–6 pivots chest, neck, head ; 7–21 joints : hipMid, chest, shoulderMid, earMid, nose, headTop, lShoulder, rShoulder,
// lElbow, rElbow, lWrist, rWrist, lKnee, rKnee, lAnkle.
using System;
using GaussianSplatting4D.Runtime.Utils;
using UnityEngine;

namespace GaussianSplatting4D.Runtime
{
    public sealed class Gaussian4DGaze
    {
        public const int Count = 22;
        public static readonly Vector4[] Off = new Vector4[Count];

        [Serializable]
        public class GazeJson { public float[] point; public bool usable = true; public string mode; }
        [Serializable]
        public class SkeletonJson
        {
            public string format; public int version; public string[] joints; public float[] up; public float fps; public int frames;
            public float[][][] positions; public GazeJson gaze;
        }

        readonly Vector3[][] m_P;          // [frame][joint]
        readonly int[] m_Ix = new int[17];
        readonly Vector3 m_Up, m_Auto;
        Vector3 m_Target;
        readonly bool m_UsableAuto;
        int m_Ref = int.MinValue;
        readonly float m_Height;
        public readonly float fps;
        /// <summary>Regard utilisable : point fixé par l'acteur, ou image de référence choisie (toujours utilisable).</summary>
        public bool usable { get; private set; }
        // angles filtrés (lacet, tangage) de la tête (rapide), du cou et du buste (plus lents) : le regard mène, le corps suit
        Vector2 m_H, m_N, m_C, m_T;      // m_T : angle total amorti ; m_H, m_N, m_C : parts tete, cou, buste
        readonly Vector4[] m_Data = new Vector4[Count];

        static readonly string[] Noms = { "nose", "left_eye", "right_eye", "left_ear", "right_ear", "left_shoulder", "right_shoulder",
            "left_elbow", "right_elbow", "left_wrist", "right_wrist", "left_hip", "right_hip", "left_knee", "right_knee", "left_ankle", "right_ankle" };
        enum K { Nose, LEye, REye, LEar, REar, LSh, RSh, LEl, REl, LWr, RWr, LHip, RHip, LKn, RKn, LAn, RAn }

        /// <summary>Skeleton from its JSON text ; throws if it cannot drive the rig (no positions or no gaze point).</summary>
        public Gaussian4DGaze(string json)
        {
            var s = json.FromJson<SkeletonJson>();
            if (s == null || s.positions == null || s.positions.Length == 0 || s.joints == null || s.gaze?.point == null || s.gaze.point.Length < 3)
                throw new ArgumentException("skeleton without positions or gaze point");
            for (int k = 0; k < 17; k++)
            {
                m_Ix[k] = Array.IndexOf(s.joints, Noms[k]);
                if (m_Ix[k] < 0) throw new ArgumentException("skeleton joint missing: " + Noms[k]);
            }
            m_P = new Vector3[s.positions.Length][];
            for (int f = 0; f < s.positions.Length; f++)
            {
                var src = s.positions[f];
                m_P[f] = new Vector3[src.Length];
                for (int j = 0; j < src.Length; j++) m_P[f][j] = new Vector3(src[j][0], src[j][1], src[j][2]);
            }
            m_Up = new Vector3(s.up[0], s.up[1], s.up[2]).normalized;
            m_Auto = m_Target = new Vector3(s.gaze.point[0], s.gaze.point[1], s.gaze.point[2]);
            fps = s.fps > 0 ? s.fps : 30;
            usable = m_UsableAuto = s.gaze.usable;
            float h = 0;
            foreach (var f in m_P) h += Vector3.Distance(f[m_Ix[(int)K.Nose]], 0.5f * (f[m_Ix[(int)K.LAn]] + f[m_Ix[(int)K.RAn]]));
            m_Height = Mathf.Max(h / m_P.Length, 1e-3f);
        }

        /// <summary>Regard de référence (06/12/2026, comme le lecteur JS) : orientation de la tête (oreilles → nez) à l'image
        /// « frame » de la vidéo, choisie dans Mes Montages ; elle suit la caméra. Négatif : point fixé du squelette.</summary>
        public void SetReference(int frame)
        {
            if (frame == m_Ref) return;
            m_Ref = frame;
            if (frame < 0) { m_Target = m_Auto; usable = m_UsableAuto; return; }
            int f = Mathf.Clamp(frame, 0, m_P.Length - 1);
            Vector3 eyes = 0.5f * (J(f, f, 0, K.LEye) + J(f, f, 0, K.REye)), ear = 0.5f * (J(f, f, 0, K.LEar) + J(f, f, 0, K.REar));
            m_Target = eyes + (J(f, f, 0, K.Nose) - ear).normalized * 2.5f;
            usable = true;
        }

        Vector3 J(int f0, int f1, float a, K k) { int j = m_Ix[(int)k]; return Vector3.LerpUnclamped(m_P[f0][j], m_P[f1][j], a); }

        static Vector4 Q(Vector3 axis, float ang) { float s = Mathf.Sin(ang / 2); return new Vector4(axis.x * s, axis.y * s, axis.z * s, Mathf.Cos(ang / 2)); }
        static Vector4 Mul(Vector4 a, Vector4 b) => new Vector4(
            a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y, a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
            a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w, a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z);
        static Vector4 Pow(Vector4 q, float t)
        {
            float w = Mathf.Clamp(q.w, -1, 1), a = 2 * Mathf.Acos(w), s = Mathf.Sqrt(1 - w * w);
            return s < 1e-8f ? new Vector4(0, 0, 0, 1) : Q(new Vector3(q.x / s, q.y / s, q.z / s), a * t);
        }
        static float Smooth(float e0, float e1, float x) { float t = Mathf.Clamp01((x - e0) / (e1 - e0)); return t * t * (3 - 2 * t); }
        // suivi entier jusqu'à a, puis vers m (06/12/2026 : activé de côté, il regarde la caméra)
        static float Soft(float x, float a, float m) => Mathf.Abs(x) <= a ? x : Mathf.Sign(x) * (a + (m - a) * (float)Math.Tanh((Mathf.Abs(x) - a) / (m - a)));

        /// <summary>Values of _Gz for video frame « frame » (fractional), camera position in model space, intensity 0…1 ;
        /// null when the rig is off (and back at rest).</summary>
        public Vector4[] Step(float frame, Vector3 cam, float intensity, bool on, float dt)
        {
            on &= usable;
            int n = m_P.Length;
            float x = Mathf.Clamp(frame, 0, n - 1);
            int f0 = Mathf.FloorToInt(x), f1 = Mathf.Min(f0 + 1, n - 1);
            float a = x - f0;
            Vector3 U = m_Up;
            Vector3 eyes = 0.5f * (J(f0, f1, a, K.LEye) + J(f0, f1, a, K.REye));
            Vector3 g0 = m_Target - eyes, g1 = cam - eyes;
            Vector3 h0 = Vector3.ProjectOnPlane(g0, U).normalized, h1 = Vector3.ProjectOnPlane(g1, U).normalized;
            float yaw = Mathf.Atan2(Vector3.Dot(U, Vector3.Cross(h0, h1)), Vector3.Dot(h0, h1));
            float El(Vector3 v) => Mathf.Asin(Mathf.Clamp(Vector3.Dot(v.normalized, U), -1, 1));
            float pitch = El(g1) - El(g0);
            float back = 1 - Smooth(135 * Mathf.Deg2Rad, 170 * Mathf.Deg2Rad, Mathf.Abs(yaw));
            float ty = on ? Soft(yaw, 60 * Mathf.Deg2Rad, 95 * Mathf.Deg2Rad) * back * intensity : 0;
            float tp = on ? Soft(pitch, 20 * Mathf.Deg2Rad, 30 * Mathf.Deg2Rad) * back * intensity : 0;
            // anatomie (07/12/2026, « pas un retard en secondes mais un déclenchement géométrique à partir du moment où la tête
            // atteint 45° ») : un seul amorti, au rythme de la tête (0,08 s), sur l'angle total ; puis à chaque image : jusqu'à 45°
            // tête et cou seuls, au-delà le buste prend 30 % de l'excédent (départ adouci sur 5°), le reste tête 55 % / cou 45 %
            var cible = new Vector2(ty, tp);
            float Lisse(float tau) => dt > 0 ? 1 - Mathf.Exp(-Mathf.Min(dt, 0.25f) / tau) : 1;
            m_T += (cible - m_T) * Lisse(0.08f);
            float tt = m_T.magnitude, xs = tt - 45 * Mathf.Deg2Rad, ks = 5 * Mathf.Deg2Rad;
            float ca = xs <= 0 ? 0 : 0.3f * (xs < ks ? xs * xs / (2 * ks) : xs - ks / 2), fc = tt > 1e-6f ? ca / tt : 0;
            m_C = m_T * fc; m_N = m_T * (1 - fc) * 0.45f; m_H = m_T * (1 - fc) * 0.55f;
            if (!on && m_T.sqrMagnitude < 1e-8f) { m_H = m_N = m_C = m_T = Vector2.zero; return null; }
            Vector3 R = Vector3.Cross(g0.normalized, U).normalized;
            Vector4 Qa(Vector2 v) => Mul(Q(U, v.x), Q(R, v.y));
            Vector4 Pos(Vector4 v) => v.w < 0 ? -v : v;
            Vector3 hip = 0.5f * (J(f0, f1, a, K.LHip) + J(f0, f1, a, K.RHip)), sh = 0.5f * (J(f0, f1, a, K.LSh) + J(f0, f1, a, K.RSh));
            Vector3 ear = 0.5f * (J(f0, f1, a, K.LEar) + J(f0, f1, a, K.REar));
            Vector3 chest = Vector3.LerpUnclamped(hip, sh, 0.45f), neck = Vector3.LerpUnclamped(sh, ear, 0.15f), top = ear + U * (0.12f * m_Height);
            float H = m_Height;
            m_Data[0] = new Vector4(1, 0.045f * H, 0.16f * H, H);   // taille : bloc de la tête (compute shader)
            m_Data[1] = Pos(Qa(m_C)); m_Data[2] = Pos(Qa(m_N)); m_Data[3] = Pos(Qa(m_H));
            m_Data[4] = chest; m_Data[5] = neck; m_Data[6] = ear;
            Vector3[] pts = { hip, chest, sh, ear, J(f0, f1, a, K.Nose), top, J(f0, f1, a, K.LSh), J(f0, f1, a, K.RSh), J(f0, f1, a, K.LEl),
                              J(f0, f1, a, K.REl), J(f0, f1, a, K.LWr), J(f0, f1, a, K.RWr), J(f0, f1, a, K.LKn), J(f0, f1, a, K.RKn), J(f0, f1, a, K.LAn) };
            for (int i = 0; i < pts.Length; i++) m_Data[7 + i] = pts[i];
            return m_Data;
        }
    }
}
