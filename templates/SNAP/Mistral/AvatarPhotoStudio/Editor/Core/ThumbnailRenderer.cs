using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// ポーズのサムネイルを撮る。
    ///
    /// 元のシーンには一切触れないよう、PreviewRenderUtility の「見えない別シーン」にアバターを複製して撮る(→ AvatarClone)。
    /// ライトはこのツールで用意した固定ライト。
    /// </summary>
    public sealed class ThumbnailRenderer : IDisposable
    {
        PreviewRenderUtility _util;
        AvatarClone _clone;

        static readonly Color Background = new Color(0.24f, 0.25f, 0.27f, 1f);
        const float Fov = 30f;

        /// <summary>体の骨に追従させている服の骨(体の骨, 服の骨)。テスト用</summary>
        public IEnumerable<(Transform baseBone, Transform merged)> FollowedBones =>
            _clone != null ? _clone.FollowedBones : Array.Empty<(Transform, Transform)>();

        /// <summary>source の複製を用意する。既に同じアバターの複製があれば何もしない</summary>
        public bool Prepare(AvatarTarget source)
        {
            if (source == null || !source.IsValid) return false;
            if (_clone != null && _clone.IsValid && _clone.Source == source.Root) return true;

            DestroyClone();
            EnsureUtility();
            _clone = AvatarClone.Create(source, _util.camera.scene, atOrigin: true, "PhotoStudio_ThumbnailHolder");
            return _clone != null;
        }

        /// <summary>clip を time で当てた全身のサムネイル(正方形)を返す。呼び出し側で破棄すること</summary>
        public Texture2D Render(AnimationClip clip, float time, int size)
        {
            if (_clone == null || !_clone.IsValid || clip == null) return null;

            _clone.Sample(clip, time);
            return RenderFramed(FramingPreset.FullBody, size);
        }

        /// <summary>表情 clip を当てた顔のアップのサムネイル(正方形)を返す。呼び出し側で破棄すること</summary>
        public Texture2D RenderExpression(AnimationClip clip, int size)
        {
            if (_clone == null || !_clone.IsValid || clip == null) return null;
            _clone.ResetPose();
            _clone.ApplyExpression(clip, 1f);
            return RenderFramed(FramingPreset.Face, size);
        }

        Texture2D RenderFramed(FramingPreset framing, int size)
        {
            var orbit = new OrbitCameraController();
            orbit.Frame(_clone.Target, framing, Fov, 1f);
            var cam = _util.camera;
            cam.fieldOfView = Fov;
            orbit.ApplyTo(cam.transform);
            cam.nearClipPlane = 0.01f;
            cam.farClipPlane = 100f;

            _util.BeginStaticPreview(new Rect(0, 0, size, size));
            _util.Render(true, false);
            return _util.EndStaticPreview();
        }

        /// <summary>アバターが編集されたときなど、複製を作り直させる</summary>
        public void Invalidate() => DestroyClone();

        void EnsureUtility()
        {
            if (_util != null) return;
            _util = new PreviewRenderUtility();
            var cam = _util.camera;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Background;
            cam.fieldOfView = Fov;
            cam.allowHDR = false;

            _util.lights[0].intensity = 1.1f;
            _util.lights[0].color = Color.white;
            _util.lights[0].transform.rotation = Quaternion.Euler(35f, 200f, 0f);
            _util.lights[1].intensity = 0.5f;
            _util.lights[1].color = new Color(0.85f, 0.9f, 1f);
            _util.lights[1].transform.rotation = Quaternion.Euler(10f, 120f, 0f);
            _util.ambientColor = new Color(0.45f, 0.45f, 0.48f);
        }

        void DestroyClone()
        {
            _clone?.Dispose();
            _clone = null;
        }

        public void Dispose()
        {
            DestroyClone();
            _util?.Cleanup();
            _util = null;
        }
    }
}
