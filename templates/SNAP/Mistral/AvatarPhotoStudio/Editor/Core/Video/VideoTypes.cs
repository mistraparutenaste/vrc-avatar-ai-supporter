using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>カットのカメラの動き</summary>
    public static class VideoMove
    {
        public const int Orbit = 0, Swing = 1, TiltUp = 2, PushIn = 3, PullOut = 4, Hold = 5;
        public static readonly string[] Labels = { "回る", "ゆらす", "見上げる", "寄る", "引く", "止める" };
        public static readonly string[] Tooltips =
        {
            "回る\n被写体のまわりをカメラが回る(360° でターンテーブル)",
            "ゆらす\n左右に少しだけ振って戻る(ループ向き)",
            "見上げる(チルトアップ)\nカメラの位置はそのまま、足元から顔へ見上げる",
            "寄る\n今の向きのまま、顔アップへ寄る",
            "引く\n今の向きのまま、全身へ引く",
            "止める\nカメラは動かさない(表情の変化・ポーズの動きを見せる)",
        };

        /// <summary>量のスライダーの名前・範囲・単位・既定・説明(量を使わない動きは name が null)</summary>
        public static (string name, float min, float max, string unit, float def, string tip) AmountOf(int move)
        {
            switch (move)
            {
                case Orbit: return ("角度", -720f, 720f, "°", 360f, "回る角度(度)。360° で 1 周(+ で右回り / - で左回り)");
                case Swing: return ("振れ幅", 5f, 60f, "°", 20f, "左右に振る角度(度)");
                case TiltUp: return ("見上げ", 0f, 1f, "", 1f, "見上げ始める低さ(0:今の高さから / 1:足元から)");
                case PushIn: return ("寄る量", 0f, 1f, "", 0.8f, "顔アップへ寄る量(0:動かない / 1:顔アップまで)");
                case PullOut: return ("引く量", 0f, 1f, "", 1f, "全身へ引く量(0:動かない / 1:全身まで)");
                default: return (null, 0f, 0f, "", 0f, null);
            }
        }
    }

    /// <summary>カットの表情</summary>
    public static class VideoFace
    {
        public const int Keep = 0, Change = 1, Back = 2;
        public static readonly string[] Labels = { "そのまま", "変える", "戻す" };
    }

    /// <summary>動画の形式</summary>
    public static class VideoFormat
    {
        public const int Mp4 = 0, Gif = 1, Png = 2;
        public static readonly string[] Labels = { "MP4", "GIF", "連番 PNG" };
        public static readonly string[] Extensions = { ".mp4", ".gif", "" };

        /// <summary>MP4(UnityEditor.Media.MediaEncoder)が使えるエディタか(Windows・macOS)</summary>
        public static bool Mp4Available =>
            Application.platform == RuntimePlatform.WindowsEditor || Application.platform == RuntimePlatform.OSXEditor;
    }

    /// <summary>動画の大きさ</summary>
    public static class VideoSize
    {
        public const int Vertical = 0, Square = 1, Horizontal = 2, Photo = 3;
        public static readonly string[] Labels = { "縦 9:16", "正方形", "横 16:9", "写真と同じ" };
        public static readonly string[] Tooltips =
        {
            "縦長 1080 × 1920(X・ショート動画向け)",
            "正方形 1080 × 1080",
            "横長 1920 × 1080",
            "書き出しタブの大きさ",
        };
        public static readonly int[] GifShortSides = { 320, 480, 640 };
        public static readonly int[] Mp4Fps = { 24, 30, 60 };
        public static readonly int[] GifFps = { 10, 15, 20, 25 };
    }

    /// <summary>ライト・粒の回り方</summary>
    public static class VideoTurn
    {
        public const int Subject = 0, Camera = 1;
        public static readonly string[] Labels = { "アバターが回る", "カメラが回り込む" };
        public static readonly string[] Tooltips =
        {
            "アバターが回る\nライト・粒・背景はカメラ側に付いたまま。ターンテーブルの上でアバターが回っているように見える",
            "カメラが回り込む\nライト・粒はその場に置いたまま、カメラだけが回る(背中側に回ると逆光になる)",
        };
    }

    /// <summary>1 つのカット(カメラの動き 1 つと秒数)</summary>
    [Serializable]
    public sealed class VideoCut
    {
        public int Move = VideoMove.Orbit;
        public float Seconds = 6f;
        public float Amount = 360f;
        public int Face;                 // VideoFace

        public const float MinSeconds = 0.5f, MaxSeconds = 15f;

        public static VideoCut Of(int move, float seconds, float amount = float.NaN, int face = VideoFace.Keep)
        {
            var c = new VideoCut { Move = move, Seconds = seconds, Face = face };
            c.Amount = float.IsNaN(amount) ? VideoMove.AmountOf(move).def : amount;
            c.Sanitize();
            return c;
        }

        /// <summary>動きを変え、量をその動きの既定にする</summary>
        public void SetMove(int move)
        {
            if (move == Move) return;
            Move = Mathf.Clamp(move, 0, VideoMove.Labels.Length - 1);
            Amount = VideoMove.AmountOf(Move).def;
        }

        public VideoCut Clone() => (VideoCut)MemberwiseClone();

        public void Sanitize()
        {
            Move = Mathf.Clamp(Move, 0, VideoMove.Labels.Length - 1);
            Seconds = Mathf.Clamp(float.IsNaN(Seconds) ? 3f : Seconds, MinSeconds, MaxSeconds);
            var a = VideoMove.AmountOf(Move);
            if (float.IsNaN(Amount)) Amount = a.def;
            if (a.name != null) Amount = Mathf.Clamp(Amount, a.min, a.max);
            Face = Mathf.Clamp(Face, 0, VideoFace.Labels.Length - 1);
        }
    }

    /// <summary>動画の設定(プロジェクトごとに EditorPrefs へ。撮影セット・雰囲気スタジオでは変えない)</summary>
    [Serializable]
    public sealed class VideoSettings
    {
        public List<VideoCut> Cuts = new List<VideoCut> { VideoCut.Of(VideoMove.Orbit, 6f) };
        public string FaceGuid = "";             // 「変える」のカットで切り替える表情(選んでいる人の表情の一覧から)
        public int Turn;                          // VideoTurn
        public bool PoseMotion = true;            // ポーズのクリップを再生する
        public bool FxMotion = true;              // 粒を動かす
        public bool SwayMotion = true;            // 風でなびかせる・髪を追従させる
        public int Format = -1;                   // VideoFormat(-1 = 未選択 → MP4 が使えれば MP4、無ければ GIF)
        public int Size;                          // VideoSize
        public int GifShortSide = 480;
        public int Mp4Fps = 30;
        public int GifFps = 15;
        public int SuperSampling = 1;             // 1 = ふつう, 2 = きれい
        public string PresetName = "ターンテーブル"; // ファイル名に使う動きの名前

        public const int MaxCuts = 8;
        public const float MaxTotalSeconds = 60f;

        /// <summary>合計の秒数</summary>
        public float Duration
        {
            get
            {
                float d = 0f;
                if (Cuts != null) foreach (var c in Cuts) d += c != null ? c.Seconds : 0f;
                return d;
            }
        }

        /// <summary>実際に使う形式(未選択・この環境で使えない MP4 は GIF)</summary>
        public int EffectiveFormat => Format == VideoFormat.Mp4 || Format < 0 ? (VideoFormat.Mp4Available ? VideoFormat.Mp4 : VideoFormat.Gif) : Format;

        public int Fps => EffectiveFormat == VideoFormat.Gif ? GifFps : Mp4Fps;

        /// <summary>書き出しの大きさ(GIF は短い辺を縮める。MP4 は偶数にそろえる)</summary>
        public Vector2Int OutputSize(int photoWidth, int photoHeight)
        {
            Vector2Int s;
            switch (Size)
            {
                case VideoSize.Vertical: s = new Vector2Int(1080, 1920); break;
                case VideoSize.Square: s = new Vector2Int(1080, 1080); break;
                case VideoSize.Horizontal: s = new Vector2Int(1920, 1080); break;
                default: s = new Vector2Int(Mathf.Max(16, photoWidth), Mathf.Max(16, photoHeight)); break;
            }
            int format = EffectiveFormat;
            if (format == VideoFormat.Gif)
            {
                int shortSide = Mathf.Min(s.x, s.y);
                if (shortSide > GifShortSide)
                {
                    float k = (float)GifShortSide / shortSide;
                    s = new Vector2Int(Mathf.Max(16, Mathf.RoundToInt(s.x * k)), Mathf.Max(16, Mathf.RoundToInt(s.y * k)));
                }
            }
            if (format == VideoFormat.Mp4)
            {
                // H.264 は幅・高さが偶数。大きすぎる写真の大きさは 4K までに縮める
                float k = Mathf.Min(1f, 3840f / Mathf.Max(s.x, s.y));
                s = new Vector2Int(Mathf.RoundToInt(s.x * k), Mathf.RoundToInt(s.y * k));
                s = new Vector2Int(Mathf.Max(16, s.x & ~1), Mathf.Max(16, s.y & ~1));
            }
            return s;
        }

        public float Aspect(int photoWidth, int photoHeight)
        {
            var s = OutputSize(photoWidth, photoHeight);
            return (float)s.x / Mathf.Max(1, s.y);
        }

        /// <summary>コマ数(t = 0, 1/fps, … 長さの手前まで)</summary>
        public int FrameCount => Mathf.Max(1, Mathf.RoundToInt(Duration * Fps));

        public VideoSettings Clone()
        {
            var v = (VideoSettings)MemberwiseClone();
            v.Cuts = new List<VideoCut>();
            if (Cuts != null) foreach (var c in Cuts) if (c != null) v.Cuts.Add(c.Clone());
            return v;
        }

        public void Sanitize()
        {
            if (Cuts == null) Cuts = new List<VideoCut>();
            Cuts.RemoveAll(c => c == null);
            if (Cuts.Count == 0) Cuts.Add(VideoCut.Of(VideoMove.Orbit, 6f));
            if (Cuts.Count > MaxCuts) Cuts.RemoveRange(MaxCuts, Cuts.Count - MaxCuts);
            foreach (var c in Cuts) c.Sanitize();
            // 合計が長すぎるときは、後ろのカットから縮める
            float over = Duration - MaxTotalSeconds;
            for (int i = Cuts.Count - 1; i >= 0 && over > 1e-4f; i--)
            {
                float cut = Mathf.Min(over, Cuts[i].Seconds - VideoCut.MinSeconds);
                Cuts[i].Seconds -= cut;
                over -= cut;
            }
            if (FaceGuid == null) FaceGuid = "";
            if (PresetName == null) PresetName = "";
            Turn = Mathf.Clamp(Turn, 0, VideoTurn.Labels.Length - 1);
            if (Format >= VideoFormat.Labels.Length) Format = -1;
            Size = Mathf.Clamp(Size, 0, VideoSize.Labels.Length - 1);
            if (Array.IndexOf(VideoSize.GifShortSides, GifShortSide) < 0) GifShortSide = 480;
            if (Array.IndexOf(VideoSize.Mp4Fps, Mp4Fps) < 0) Mp4Fps = 30;
            if (Array.IndexOf(VideoSize.GifFps, GifFps) < 0) GifFps = 15;
            SuperSampling = SuperSampling >= 2 ? 2 : 1;
        }
    }

    /// <summary>動きのプリセット</summary>
    public static class VideoPresets
    {
        public sealed class Preset
        {
            public string Name, Tooltip;
            public Func<float, VideoCut[]> Cuts; // 引数:ポーズのクリップの長さ(無ければ 0)
        }

        public static readonly Preset[] All =
        {
            new Preset { Name = "ターンテーブル", Tooltip = "360° 回る(6 秒)。ループ GIF 向き",
                Cuts = _ => new[] { VideoCut.Of(VideoMove.Orbit, 6f, 360f) } },
            new Preset { Name = "ゆらゆら", Tooltip = "左右に少しだけ振って戻る(4 秒)。軽いループ",
                Cuts = _ => new[] { VideoCut.Of(VideoMove.Swing, 4f, 20f) } },
            new Preset { Name = "チルトアップ", Tooltip = "足元から顔へ見上げる(3.5 秒)。衣装の全身を見せる",
                Cuts = _ => new[] { VideoCut.Of(VideoMove.TiltUp, 2.5f, 1f), VideoCut.Of(VideoMove.Hold, 1f) } },
            new Preset { Name = "寄って表情", Tooltip = "顔に寄りながら表情を変える(4.5 秒)。「変える表情」を選んでください",
                Cuts = _ => new[] { VideoCut.Of(VideoMove.Hold, 0.8f), VideoCut.Of(VideoMove.PushIn, 2.2f, 0.8f, VideoFace.Change), VideoCut.Of(VideoMove.Hold, 1.5f) } },
            new Preset { Name = "お披露目", Tooltip = "見上げる → 360° 回る → 顔に寄って表情(11 秒)。X の告知向け",
                Cuts = _ => new[] { VideoCut.Of(VideoMove.TiltUp, 2.5f, 1f), VideoCut.Of(VideoMove.Orbit, 5f, 360f),
                    VideoCut.Of(VideoMove.PushIn, 2f, 0.8f, VideoFace.Change), VideoCut.Of(VideoMove.Hold, 1.5f) } },
            new Preset { Name = "表情ループ", Tooltip = "カメラは止めて、表情が変わって戻る(4 秒)。ループ GIF 向き",
                Cuts = _ => new[] { VideoCut.Of(VideoMove.Hold, 1.2f), VideoCut.Of(VideoMove.Hold, 1.6f, float.NaN, VideoFace.Change),
                    VideoCut.Of(VideoMove.Hold, 1.2f, float.NaN, VideoFace.Back) } },
            new Preset { Name = "ポーズ動画", Tooltip = "動きのあるポーズのクリップを、始めから終わりまで(カメラは止める)",
                Cuts = clip => new[] { VideoCut.Of(VideoMove.Hold, clip > 0.05f ? Mathf.Min(clip, VideoCut.MaxSeconds) : 4f) } },
        };

        public static string[] Names => Array.ConvertAll(All, p => p.Name);

        /// <summary>プリセットのカットにする(変える表情・形式などはそのまま)</summary>
        public static void Apply(int index, VideoSettings v, float clipLength)
        {
            if (index < 0 || index >= All.Length || v == null) return;
            var p = All[index];
            v.Cuts = new List<VideoCut>(p.Cuts(clipLength));
            v.PresetName = p.Name;
            if (p.Name == "ポーズ動画") v.PoseMotion = true;
            v.Sanitize();
        }
    }
}
