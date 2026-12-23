using System;
using System.Collections.Generic;
using UnityEngine;

namespace AvatarPhotoStudio.Editor
{
    /// <summary>設定資料シートに印字するアバターのスペック・推定身長の集計結果</summary>
    [Serializable]
    public sealed class AvatarSpec
    {
        public int Triangles;
        public int MaterialSlots;
        public int UniqueMaterials;
        public int SkinnedMeshes;
        public int StaticMeshes;
        public int PhysBoneComponents;
        public int PhysBoneTransforms;
        public int PhysBoneColliders;
        public float EstimatedHeightMeters;

        public int TotalMeshes => SkinnedMeshes + StaticMeshes;

        /// <summary>シート表示用の推定身長(例: 約 142 cm)</summary>
        public string FormatHeight()
        {
            if (EstimatedHeightMeters <= 0.05f) return "";
            return $"約 {Mathf.RoundToInt(EstimatedHeightMeters * 100f)} cm";
        }

        /// <summary>シート表示用のスペック文字列(複数行、BOOTH・納品仕様向け)</summary>
        public string FormatSpec()
        {
            var lines = new List<string>
            {
                $"△ {Triangles:N0}   /   Mat {UniqueMaterials} (Slots {MaterialSlots})   /   Mesh {TotalMeshes}",
            };
            if (PhysBoneComponents > 0 || PhysBoneColliders > 0)
                lines.Add($"PB {PhysBoneComponents}   /   PB Bones {PhysBoneTransforms}   /   Colliders {PhysBoneColliders}");
            return string.Join("\n", lines);
        }
    }

    /// <summary>
    /// 撮影用の複製アバターから、△ポリゴン数・マテリアル数・メッシュ数・PhysBone 数・推定身長を集計する。
    /// MA Shape Changer(Delete) 適用後の複製から数えるため、ビルド後に近い値になる。外部依存なし。
    /// </summary>
    public static class AvatarSpecCollector
    {
        public static AvatarSpec Collect(AvatarClone clone)
        {
            if (clone == null || !clone.IsValid) return new AvatarSpec();
            return Collect(clone.Root, clone.Target);
        }

        public static AvatarSpec Collect(GameObject root, AvatarTarget target)
        {
            var spec = new AvatarSpec();
            if (root == null) return spec;

            var uniqueMats = new HashSet<Material>();

            foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                if (smr == null || !smr.enabled || !smr.gameObject.activeInHierarchy) continue;
                spec.SkinnedMeshes++;
                if (smr.sharedMesh != null) spec.Triangles += CountTriangles(smr.sharedMesh);
                CountMaterials(smr.sharedMaterials, uniqueMats, ref spec.MaterialSlots);
            }

            foreach (var mr in root.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (mr == null || !mr.enabled || !mr.gameObject.activeInHierarchy) continue;
                var mf = mr.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                spec.StaticMeshes++;
                spec.Triangles += CountTriangles(mf.sharedMesh);
                CountMaterials(mr.sharedMaterials, uniqueMats, ref spec.MaterialSlots);
            }

            spec.UniqueMaterials = uniqueMats.Count;

            // PhysBone / DynamicBone の集計(既存の PhysBoneReader を再利用)
            var chains = PhysBoneReader.Read(root, out _);
            spec.PhysBoneComponents = chains.Count;
            var pbBones = new HashSet<Transform>();
            var pbCols = new HashSet<SwayCollider>();
            foreach (var ch in chains)
            {
                if (ch.Root != null) CollectChainBones(ch.Root, ch.Ignore, pbBones);
                foreach (var col in ch.Colliders) if (col != null) pbCols.Add(col);
            }
            spec.PhysBoneTransforms = pbBones.Count;
            spec.PhysBoneColliders = pbCols.Count;

            // 推定身長:ボーン範囲から頭頂〜足元を算出
            if (target != null && target.IsValid && OrbitCameraController.ComputeBodyHeight(target, out float footY, out float headTopY))
                spec.EstimatedHeightMeters = Mathf.Max(0f, headTopY - footY);

            return spec;
        }

        static int CountTriangles(Mesh mesh)
        {
            int total = 0;
            int subs = mesh.subMeshCount;
            for (int s = 0; s < subs; s++)
            {
                if (mesh.GetTopology(s) != MeshTopology.Triangles) continue;
                total += (int)(mesh.GetIndexCount(s) / 3u);
            }
            return total;
        }

        static void CountMaterials(Material[] mats, HashSet<Material> unique, ref int slots)
        {
            if (mats == null) return;
            slots += mats.Length;
            for (int i = 0; i < mats.Length; i++)
                if (mats[i] != null) unique.Add(mats[i]);
        }

        static void CollectChainBones(Transform t, List<Transform> ignore, HashSet<Transform> visited)
        {
            if (t == null || (ignore != null && ignore.Contains(t))) return;
            if (!visited.Add(t)) return;
            for (int i = 0; i < t.childCount; i++)
                CollectChainBones(t.GetChild(i), ignore, visited);
        }
    }
}
