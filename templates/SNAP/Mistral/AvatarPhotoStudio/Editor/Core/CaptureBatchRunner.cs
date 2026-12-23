using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>
    /// 複数カットの自動連写(紹介シート一式・設定資料三面図・表情カタログ・EX アイコン)で共通する
    /// 「状態の退避 → 進捗バー付き連続撮影 → 完了/キャンセル/例外時の確実な復元」を担う基盤クラス。
    ///
    /// 退避対象:
    ///   - StudioSettings(解像度・背景・ライト・影・効果・演出など全体)
    ///   - カメラ(OrbitCameraController・FOV・orthographic・orthographicSize・clip 範囲)
    ///   - 被写体全員の Visible 状態
    ///   - 選んでいる被写体のポーズ(クリップ・時刻・微調整・反転)と表情(クリップ・強さ)
    /// </summary>
    public sealed class CaptureBatchRunner : IDisposable
    {
        readonly StudioSceneManager _studio;
        readonly StudioSettings _settings;
        readonly OrbitCameraController _orbit;
        readonly Func<float> _getFov;
        readonly Action<float> _setFov;
        readonly Action _applyCamera;
        readonly Action _updateGaze;
        readonly Action _refreshPreview;

        readonly string _savedSettings;
        readonly string _savedOrbit;
        readonly float _savedFov;
        readonly bool _savedOrtho;
        readonly float _savedOrthoSize;
        readonly float _savedNear;
        readonly float _savedFar;
        readonly List<bool> _savedVisible;

        // 選んでいる被写体のポーズ・表情
        readonly PoseApplier _pose;
        readonly AnimationClip _savedPoseClip;
        readonly float _savedPoseTime;
        readonly bool _savedPoseMirror;
        readonly List<KeyValuePair<HumanBodyBones, Quaternion>> _savedBoneOffsets;
        readonly AnimationClip _savedExprClip;
        readonly float _savedExprStrength;
        readonly List<KeyValuePair<string, float>> _savedFaceShapes;
        readonly Action _restoreExternalState;

        bool _disposed;

        public CaptureBatchRunner(
            StudioSceneManager studio,
            StudioSettings settings,
            OrbitCameraController orbit,
            Func<float> getFov,
            Action<float> setFov,
            Action applyCamera,
            Action updateGaze,
            Action refreshPreview,
            IEnumerable<KeyValuePair<HumanBodyBones, Quaternion>> currentBoneOffsets = null,
            Action restoreExternalState = null)
        {
            _studio = studio;
            _settings = settings;
            _orbit = orbit;
            _getFov = getFov;
            _setFov = setFov;
            _applyCamera = applyCamera;
            _updateGaze = updateGaze;
            _refreshPreview = refreshPreview;
            _restoreExternalState = restoreExternalState;

            _savedSettings = settings != null ? JsonUtility.ToJson(settings) : null;
            _savedOrbit = orbit != null ? JsonUtility.ToJson(orbit) : null;
            _savedFov = getFov != null ? getFov() : StudioSceneManager.DefaultFov;

            var cam = studio != null ? studio.Camera : null;
            if (cam != null)
            {
                _savedOrtho = cam.orthographic;
                _savedOrthoSize = cam.orthographicSize;
                _savedNear = cam.nearClipPlane;
                _savedFar = cam.farClipPlane;
            }

            _savedVisible = new List<bool>();
            if (studio != null)
            {
                foreach (var sub in studio.Subjects)
                    _savedVisible.Add(sub.Visible);
            }

            _pose = studio?.Active?.Pose;
            if (_pose != null)
            {
                _savedPoseClip = _pose.IsApplied ? _pose.Clip : null;
                _savedPoseTime = _pose.Time;
                _savedPoseMirror = _pose.Mirrored;
                _savedBoneOffsets = currentBoneOffsets != null
                    ? new List<KeyValuePair<HumanBodyBones, Quaternion>>(currentBoneOffsets)
                    : (_pose.BoneOffsets != null ? new List<KeyValuePair<HumanBodyBones, Quaternion>>(_pose.BoneOffsets) : null);
                _savedExprClip = _pose.Expression;
                _savedExprStrength = _pose.ExpressionStrength;
                _savedFaceShapes = _pose.FaceShapes != null
                    ? new List<KeyValuePair<string, float>>(_pose.FaceShapes)
                    : null;
            }
        }

        /// <summary>選んでいる被写体だけを一時表示し、他の被写体を隠す(三面図・表情カタログ用)</summary>
        public void IsolateActiveSubject()
        {
            if (_studio == null || _studio.Subjects.Count <= 1) return;
            int active = _studio.ActiveIndex;
            for (int i = 0; i < _studio.Subjects.Count; i++)
                _studio.SetVisible(i, i == active);
        }

        /// <summary>カメラを平行投影モードへ切り替える(Dispose で必ず透視投影へ戻る)</summary>
        public void SetOrthographic(bool ortho, float orthoSize = 1f)
        {
            var cam = _studio?.Camera;
            if (cam == null) return;
            cam.orthographic = ortho;
            if (ortho)
            {
                cam.orthographicSize = Mathf.Max(0.05f, orthoSize);
                cam.nearClipPlane = 0.01f;
                cam.farClipPlane = 100f;
            }
            else
            {
                cam.nearClipPlane = _savedNear;
                cam.farClipPlane = _savedFar;
            }
        }

        /// <summary>
        /// キャンセル可能な進捗バーを出して count ステップを実行する。
        /// 途中でキャンセルされたら true、最後まで完了したら false を返す。
        /// </summary>
        public static bool RunSteps(string title, int count, Func<int, string> labelOf, Action<int> step)
        {
            if (count <= 0) return false;
            try
            {
                for (int i = 0; i < count; i++)
                {
                    string info = labelOf != null ? labelOf(i) : $"{i + 1}/{count}";
                    if (EditorUtility.DisplayCancelableProgressBar(title, info, (float)i / count))
                        return true;
                    step(i);
                }
                return false;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            EditorUtility.ClearProgressBar();

            if (_settings != null && _savedSettings != null)
                JsonUtility.FromJsonOverwrite(_savedSettings, _settings);

            // ポーズ復元前にアクティブ被写体が一時非表示なら先に起こしてから復元し、最後に元の表示状態へ戻す
            if (_pose != null)
            {
                if (_studio != null && _studio.ActiveIndex >= 0 && !_studio.Active.Visible)
                    _studio.SetVisible(_studio.ActiveIndex, true);
                if (_savedPoseClip != null) _pose.Apply(_savedPoseClip, _savedPoseTime, out _);
                else _pose.Release();
                _pose.SetMirror(_savedPoseMirror);
                if (_savedBoneOffsets != null) _pose.SetBoneOffsets(_savedBoneOffsets);
                _pose.SetExpression(_savedExprClip);
                _pose.SetExpressionStrength(_savedExprStrength);
                _pose.ClearFaceShapes();
                if (_savedFaceShapes != null)
                    foreach (var kv in _savedFaceShapes) _pose.SetFaceShape(kv.Key, kv.Value);
            }

            if (_studio != null)
            {
                for (int i = 0; i < _savedVisible.Count && i < _studio.Subjects.Count; i++)
                    _studio.SetVisible(i, _savedVisible[i]);
            }

            if (_orbit != null && _savedOrbit != null)
                JsonUtility.FromJsonOverwrite(_savedOrbit, _orbit);
            _setFov?.Invoke(_savedFov);

            var cam = _studio?.Camera;
            if (cam != null)
            {
                cam.orthographic = _savedOrtho;
                cam.orthographicSize = _savedOrthoSize;
                cam.nearClipPlane = _savedNear;
                cam.farClipPlane = _savedFar;
            }

            _restoreExternalState?.Invoke();
            _applyCamera?.Invoke();
            _updateGaze?.Invoke();
            _refreshPreview?.Invoke();
        }
    }
}
