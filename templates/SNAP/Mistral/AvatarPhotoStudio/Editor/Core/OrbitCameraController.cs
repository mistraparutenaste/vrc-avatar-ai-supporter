using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    public enum FramingPreset { FullBody, UpperBody, Face }

    /// <summary>
    /// 撮影カメラを「注視点(Pivot)の周りを回る」形で動かす。プレビュー上のドラッグ/ホイール操作に使う。
    /// 状態は Pivot・Yaw・Pitch・Distance だけ。カメラの Transform へは ApplyTo で書き込む。
    /// </summary>
    [Serializable]
    public sealed class OrbitCameraController
    {
        public Vector3 Pivot;
        public float Yaw;
        public float Pitch;
        public float Distance = 3f;

        public void CopyFrom(OrbitCameraController other)
        {
            if (other == null) return;
            Pivot = other.Pivot;
            Yaw = other.Yaw;
            Pitch = other.Pitch;
            Distance = other.Distance;
        }

        const float OrbitSpeed = 0.3f;   // 度 / ピクセル
        const float MinDistance = 0.05f;
        const float MaxDistance = 200f;

        public Quaternion Rotation => Quaternion.Euler(Pitch, Yaw, 0f);

        /// <summary>
        /// カメラの現在の Transform から状態を読み直す(Scene ビューでカメラを動かされた場合に備えて、操作開始時に呼ぶ)。
        /// Distance は保ったまま、カメラの前方 Distance の点を注視点にする。
        /// </summary>
        public void SyncFrom(Transform cam)
        {
            var e = cam.rotation.eulerAngles;
            Pitch = Mathf.DeltaAngle(0f, e.x);
            Yaw = e.y;
            if (Distance < MinDistance) Distance = 3f;
            Pivot = cam.position + cam.forward * Distance;
        }

        /// <summary>注視点の候補(アバターの胸など)を使って、Distance も含めて読み直す</summary>
        public void SyncFrom(Transform cam, Vector3 pivotHint)
        {
            float d = Vector3.Dot(pivotHint - cam.position, cam.forward);
            Distance = d > MinDistance ? d : Mathf.Max(MinDistance, Vector3.Distance(pivotHint, cam.position));
            SyncFrom(cam);
        }

        public void ApplyTo(Transform cam)
        {
            var rot = Rotation;
            cam.rotation = rot;
            cam.position = Pivot - rot * Vector3.forward * Distance;
        }

        public void Orbit(Vector2 mouseDelta)
        {
            Yaw = Mathf.Repeat(Yaw + mouseDelta.x * OrbitSpeed, 360f);
            Pitch = Mathf.Clamp(Pitch + mouseDelta.y * OrbitSpeed, -89f, 89f);
        }

        /// <summary>画面上で mouseDelta ピクセル分、注視点を平行移動する(つかんで動かす感覚)</summary>
        public void Pan(Vector2 mouseDelta, float viewHeightPixels, float fov)
        {
            if (viewHeightPixels <= 1f) return;
            float worldPerPixel = 2f * Distance * Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad) / viewHeightPixels;
            var rot = Rotation;
            Pivot += rot * new Vector3(-mouseDelta.x * worldPerPixel, mouseDelta.y * worldPerPixel, 0f);
        }

        /// <summary>ホイール(正で引く、負で寄る)</summary>
        public void Zoom(float wheelDelta)
        {
            Distance = Mathf.Clamp(Distance * Mathf.Exp(wheelDelta * 0.04f), MinDistance, MaxDistance);
        }

        public void SetFromView(Vector3 position, Quaternion rotation, float distance)
        {
            Distance = Mathf.Clamp(distance, MinDistance, MaxDistance);
            var e = rotation.eulerAngles;
            Pitch = Mathf.Clamp(Mathf.DeltaAngle(0f, e.x), -89f, 89f);
            Yaw = e.y;
            Pivot = position + Rotation * Vector3.forward * Distance;
        }

        // ---- 全身 / 上半身 / 顔アップ ----------------------------------------

        /// <summary>
        /// Head・Hips などのボーン位置から、アバター正面から見た構図を計算して状態に設定する。
        /// fov は縦方向の画角、aspect は出力の幅/高さ。
        /// </summary>
        public bool Frame(AvatarTarget target, FramingPreset preset, float fov, float aspect)
        {
            if (target == null || !target.IsValid) return false;
            return Frame(new[] { target }, preset, fov, aspect, target.Forward);
        }

        /// <summary>
        /// 複数人:targets 全員が入る構図。forward の向き(ステージの正面)から見る。顔アップは全員の顔が入る。
        /// 1 人なら Frame(target, ...) と同じ結果
        /// </summary>
        public bool Frame(IReadOnlyList<AvatarTarget> targets, FramingPreset preset, float fov, float aspect, Vector3 forward)
        {
            if (targets == null || targets.Count == 0) return false;
            var people = new List<(AvatarTarget t, Transform head, Transform hips, Transform neck, float headLen, float headTopY)>();
            foreach (var target in targets)
            {
                if (target == null || !target.IsValid) continue;
                var head = target.GetBone(HumanBodyBones.Head);
                var hips = target.GetBone(HumanBodyBones.Hips);
                if (head == null || hips == null) continue;
                var neck = target.GetBone(HumanBodyBones.Neck);
                // 頭頂の推定:首→頭の長さの約 2.2 倍を頭の上に足す(髪のぶん少し多め)
                float headLen = neck != null ? Vector3.Distance(neck.position, head.position) : 0.1f;
                people.Add((target, head, hips, neck, headLen, head.position.y + Mathf.Max(headLen * 2.2f, 0.12f)));
            }
            if (people.Count == 0) return false;

            Vector3 avatarForward = Vector3.ProjectOnPlane(forward, Vector3.up);
            avatarForward = avatarForward.sqrMagnitude < 1e-6f ? Vector3.forward : avatarForward.normalized;
            Quaternion rot = Quaternion.LookRotation(-avatarForward, Vector3.up); // アバターの正面から見る
            Vector3 right = rot * Vector3.right;

            var points = new List<Vector3>();
            float headTopY = float.MinValue, faceBottom = float.MaxValue, hipsY = float.MaxValue;
            foreach (var p in people)
            {
                for (var b = HumanBodyBones.Hips; b < HumanBodyBones.LastBone; b++)
                {
                    var t = p.t.GetBone(b);
                    if (t != null) points.Add(t.position);
                }
                points.Add(new Vector3(p.head.position.x, p.headTopY, p.head.position.z));
                headTopY = Mathf.Max(headTopY, p.headTopY);
                faceBottom = Mathf.Min(faceBottom, (p.neck != null ? p.neck.position.y : p.head.position.y - p.headLen) - p.headLen * 0.4f);
                hipsY = Mathf.Min(hipsY, p.hips.position.y);
            }

            float minY = float.MaxValue, maxY = float.MinValue;
            foreach (var p in points) { minY = Mathf.Min(minY, p.y); maxY = Mathf.Max(maxY, p.y); }
            float footY = minY - 0.03f; // 靴底のぶん
            // バンザイなどで手が頭より上にあるときは、手(指先のぶん少し上まで)も入れる
            float bodyTopY = Mathf.Max(headTopY, maxY + 0.08f);

            float top, bottom, margin;
            switch (preset)
            {
                case FramingPreset.FullBody:
                    top = bodyTopY; bottom = footY; margin = 0.06f;
                    break;
                case FramingPreset.UpperBody:
                    top = bodyTopY; bottom = hipsY - (headTopY - hipsY) * 0.05f; margin = 0.06f;
                    break;
                default: // Face
                    top = headTopY; bottom = faceBottom; margin = 0.2f; // 耳・髪がはみ出しやすいので広め
                    break;
            }

            // 横方向:縦の範囲に入っている点の左右の広がり(顔アップは頭を中心に)
            float minX = float.MaxValue, maxX = float.MinValue, maxDepth = 0f;
            Vector3 basis = people[0].hips.position;
            foreach (var p in points)
            {
                if (p.y < bottom || p.y > top) continue;
                float x = Vector3.Dot(p - basis, right);
                minX = Mathf.Min(minX, x);
                maxX = Mathf.Max(maxX, x);
                maxDepth = Mathf.Max(maxDepth, Vector3.Dot(p - basis, avatarForward));
            }
            if (preset == FramingPreset.Face || minX > maxX)
            {
                float half = (top - bottom) * 0.5f;
                minX = float.MaxValue; maxX = float.MinValue;
                foreach (var p in people)
                {
                    float hx = Vector3.Dot(p.head.position - basis, right);
                    minX = Mathf.Min(minX, hx - half); maxX = Mathf.Max(maxX, hx + half);
                }
            }

            float height = (top - bottom) * (1f + margin * 2f);
            float width = (maxX - minX) * (1f + margin * 2f);
            float tanV = Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);
            float dist = Mathf.Max(height * 0.5f / tanV, width * 0.5f / (tanV * Mathf.Max(0.01f, aspect)));

            Vector3 center = basis + right * ((minX + maxX) * 0.5f);
            center.y = (top + bottom) * 0.5f;

            Pivot = center;
            Distance = Mathf.Clamp(dist + maxDepth, MinDistance, MaxDistance);
            var e = rot.eulerAngles;
            Yaw = e.y;
            Pitch = 0f;
            return true;
        }

        /// <summary>アバターの足元〜頭頂(m)をボーン位置から求める(身長推定・三面図の水平揃えに使う)</summary>
        public static bool ComputeBodyHeight(AvatarTarget target, out float footY, out float headTopY)
        {
            footY = 0f;
            headTopY = 0f;
            if (target == null || !target.IsValid) return false;
            var head = target.GetBone(HumanBodyBones.Head);
            var hips = target.GetBone(HumanBodyBones.Hips);
            if (head == null || hips == null) return false;
            var neck = target.GetBone(HumanBodyBones.Neck);
            float headLen = neck != null ? Vector3.Distance(neck.position, head.position) : 0.1f;
            headTopY = head.position.y + Mathf.Max(headLen * 2.2f, 0.12f);
            float minY = float.MaxValue;
            for (var b = HumanBodyBones.Hips; b < HumanBodyBones.LastBone; b++)
            {
                var t = target.GetBone(b);
                if (t != null) minY = Mathf.Min(minY, t.position.y);
            }
            if (minY > headTopY) return false;
            footY = minY - 0.03f;
            return true;
        }

        /// <summary>
        /// 三面図(平行投影)の構図を計算する。
        /// yawOffset(0 = 正面, 90 = 横, 180 = 後ろ)を変えても、全身カットでは必ず同じ Pivot.y と orthoSize になり、
        /// 正面・横・後ろを並べたときに頭頂・肩・腰・足元が 1px の狂いもなく水平に揃う。
        /// </summary>
        public bool FrameOrthographic(AvatarTarget target, FramingPreset preset, float aspect, float yawOffset, out float orthoSize, float distance = 10f)
        {
            orthoSize = 1f;
            if (target == null || !target.IsValid) return false;
            var head = target.GetBone(HumanBodyBones.Head);
            var hips = target.GetBone(HumanBodyBones.Hips);
            if (head == null || hips == null) return false;
            var neck = target.GetBone(HumanBodyBones.Neck);
            float headLen = neck != null ? Vector3.Distance(neck.position, head.position) : 0.1f;
            float headTopY = head.position.y + Mathf.Max(headLen * 2.2f, 0.12f);
            float faceBottom = (neck != null ? neck.position.y : head.position.y - headLen) - headLen * 0.4f;

            Vector3 avatarForward = Vector3.ProjectOnPlane(target.Forward, Vector3.up);
            avatarForward = avatarForward.sqrMagnitude < 1e-6f ? Vector3.forward : avatarForward.normalized;
            Quaternion frontRot = Quaternion.LookRotation(-avatarForward, Vector3.up);
            Vector3 right = frontRot * Vector3.right;

            var points = new List<Vector3>();
            float minY = float.MaxValue, maxY = float.MinValue;
            for (var b = HumanBodyBones.Hips; b < HumanBodyBones.LastBone; b++)
            {
                var t = target.GetBone(b);
                if (t == null) continue;
                points.Add(t.position);
                minY = Mathf.Min(minY, t.position.y);
                maxY = Mathf.Max(maxY, t.position.y);
            }
            points.Add(new Vector3(head.position.x, headTopY, head.position.z));

            float footY = minY - 0.03f;
            float bodyTopY = Mathf.Max(headTopY, maxY + 0.08f);
            float top, bottom, margin;
            switch (preset)
            {
                case FramingPreset.FullBody:
                    top = bodyTopY; bottom = footY; margin = 0.07f;
                    break;
                case FramingPreset.UpperBody:
                    top = bodyTopY; bottom = hips.position.y - (headTopY - hips.position.y) * 0.05f; margin = 0.07f;
                    break;
                default: // Face
                    top = headTopY; bottom = faceBottom; margin = 0.22f;
                    break;
            }

            // 正面幅と横幅の大きい方から共通の横幅を算出し、どの向きでも同じ倍率(orthoSize)で収まるようにする
            Vector3 basis = preset == FramingPreset.Face ? head.position : hips.position;
            float maxAbsX = 0f, maxAbsZ = 0f;
            if (preset == FramingPreset.Face)
            {
                maxAbsX = maxAbsZ = (top - bottom) * 0.5f;
            }
            else
            {
                foreach (var p in points)
                {
                    if (p.y < bottom || p.y > top) continue;
                    maxAbsX = Mathf.Max(maxAbsX, Mathf.Abs(Vector3.Dot(p - basis, right)));
                    maxAbsZ = Mathf.Max(maxAbsZ, Mathf.Abs(Vector3.Dot(p - basis, avatarForward)));
                }
                // 肩・腕・衣装の厚みの余裕を足す
                maxAbsX += 0.12f;
                maxAbsZ += 0.15f;
            }

            float halfH = (top - bottom) * 0.5f * (1f + margin * 2f);
            float halfW = Mathf.Max(maxAbsX, maxAbsZ) * (1f + margin * 2f);
            orthoSize = Mathf.Max(0.05f, Mathf.Max(halfH, halfW / Mathf.Max(0.05f, aspect)));

            Vector3 center = basis;
            center.y = (top + bottom) * 0.5f;
            Pivot = center;
            Distance = Mathf.Clamp(distance, MinDistance, MaxDistance);
            Yaw = Mathf.Repeat(frontRot.eulerAngles.y + yawOffset, 360f);
            Pitch = 0f;
            return true;
        }

        /// <summary>複数人の胸あたりの中央(回転の中心の初期値)</summary>
        public static Vector3 ChestPoint(IReadOnlyList<AvatarTarget> targets)
        {
            if (targets == null || targets.Count == 0) return Vector3.up;
            Vector3 sum = Vector3.zero;
            foreach (var t in targets) sum += ChestPoint(t);
            return sum / targets.Count;
        }

        /// <summary>アバターの胸あたり(Hips と Head の中間)。回転の中心の初期値に使う</summary>
        public static Vector3 ChestPoint(AvatarTarget target)
        {
            var head = target?.GetBone(HumanBodyBones.Head);
            var hips = target?.GetBone(HumanBodyBones.Hips);
            if (head != null && hips != null) return (head.position + hips.position) * 0.5f;
            return target != null && target.Root != null ? target.Root.transform.position + Vector3.up : Vector3.up;
        }
    }
}
