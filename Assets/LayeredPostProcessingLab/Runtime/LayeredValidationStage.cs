using UnityEngine;

namespace Nova.LayeredPostProcessingLab
{
    // 使用场景里真实的通道材质。临时贴图、对照物及属性块仅存在于运行时。
    [System.Serializable]
    public sealed class LayeredValidationStage
    {
        public GameObject Fireball;
        public GameObject Shockwave;
        public GameObject Beam;
        public GameObject AlphaBack;
        public GameObject AlphaFront;
        public GameObject Spark;
        public GameObject Pillar;
        public GameObject Wall;
        public GameObject Ground;

        GameObject reference;
        Texture2D radial;

        public bool IsBound => Fireball && Shockwave && Beam && AlphaBack && AlphaFront && Spark && Pillar && Wall && Ground;

        internal void Prepare(Transform parent)
        {
            if (reference != null)
            {
                return;
            }

            // 黑底上将同一张线性径向贴图、同一 HDR 辐射值交给两种渲染路径。
            // 贴图 Alpha 恒为 1，使右侧 SrcAlpha + One 与左侧普通不透明 Unlit 的输入完全相同。
            const int size = 256;
            radial = new Texture2D(size, size, TextureFormat.RGBA32, false, true)
            {
                name = "Lab 固定光斑",
                wrapMode = TextureWrapMode.Clamp
            };
            Color32[] pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float u = (x + 0.5f) * 2f / size - 1f;
                    float v = (y + 0.5f) * 2f / size - 1f;
                    float r = Mathf.Sqrt(u * u + v * v);
                    float energy = Mathf.SmoothStep(1f, 0f, r);
                    pixels[y * size + x] = new Color(energy, energy, energy, 1f);
                }
            }

            radial.SetPixels32(pixels);
            radial.Apply(false, true);
            Material fire = Fireball.GetComponent<Renderer>().sharedMaterial;
            Color color = fire.GetColor("_BaseColor") * fire.GetFloat("_EmissionStrength");
            color.a = 1f;
            reference = new GameObject("普通场景对照", typeof(MeshFilter), typeof(MeshRenderer));
            reference.transform.SetParent(parent, false);
            reference.GetComponent<MeshFilter>().sharedMesh = Fireball.GetComponent<MeshFilter>().sharedMesh;
            var renderer = reference.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = Wall.GetComponent<Renderer>().sharedMaterial;
            // Unlit 的普通颜色属性会将输入从 sRGB 转到线性。用向量原样传入已线性化的 HDR 值。
            MaterialPropertyBlock block = new();
            block.SetTexture("_BaseMap", radial);
            block.SetVector("_BaseMap_ST", new Vector4(1f, 1f, 0f, 0f));
            block.SetVector("_BaseColor", color);
            renderer.SetPropertyBlock(block);

            // 固定所有 UV 动画相位，切换预设时保持相同轮廓。
            block.Clear();
            block.SetTexture("_BaseMap", radial);
            block.SetVector("_UVSpeed", Vector4.zero);
            block.SetVector("_DistortionUVSpeed", Vector4.zero);
            Fireball.GetComponent<Renderer>().SetPropertyBlock(block);
            Spark.GetComponent<Renderer>().SetPropertyBlock(block);

            block.Clear();
            block.SetVector("_UVSpeed", Vector4.zero);
            block.SetTexture("_MaskMap", radial);
            block.SetFloat("_DistortionStrength", 0.095f);
            Shockwave.GetComponent<Renderer>().SetPropertyBlock(block);

            block.Clear();
            block.SetTexture("_BaseMap", Texture2D.whiteTexture);
            block.SetVector("_UVSpeed", Vector4.zero);
            AlphaBack.GetComponent<Renderer>().SetPropertyBlock(block);
            AlphaFront.GetComponent<Renderer>().SetPropertyBlock(block);
            Beam.GetComponent<Renderer>().SetPropertyBlock(block);

            block.Clear();
            block.SetVector("_BaseMap_ST", new Vector4(8f, 5f, 0.1f, 0.1f));
            block.SetColor("_BaseColor", new Color(0.22f, 0.36f, 0.52f, 1f));
            Wall.GetComponent<Renderer>().SetPropertyBlock(block);
            Wall.transform.position = new Vector3(0f, 0f, 4f);
            Wall.transform.localScale = new Vector3(24f, 15f, 1f);
            Ground.SetActive(false);
        }

        internal void Present(LayeredValidationCase selection)
        {
            LayeredLabGroup group = selection.Group;
            bool pair = group == LayeredLabGroup.Scene;
            bool occlusion = group == LayeredLabGroup.Occlusion;
            bool protection = group == LayeredLabGroup.Protection;
            bool beam = group == LayeredLabGroup.Distortion || group == LayeredLabGroup.Channels;
            bool bloom = group == LayeredLabGroup.Bloom;

            Place(reference, pair, -1.62f, 0f, 0f, 2.65f, 2.65f);
            Place(Fireball, pair || bloom || occlusion || group == LayeredLabGroup.Tone || group == LayeredLabGroup.ColorAdjust,
                pair ? 1.62f : 0f, 0f, 0f, pair ? 2.65f : 3.25f, pair ? 2.65f : 3.25f);
            Place(AlphaBack, selection.Layers >= 1, -0.52f, 0.14f, 0.2f, 2.1f, 2.1f);
            Place(AlphaFront, selection.Layers >= 2, 0.52f, -0.14f, 0f, 2.1f, 2.1f);
            Place(Spark, selection.AddSpark || bloom, bloom ? 1.55f : 0f, bloom ? 0.72f : 0f,
                -0.2f, bloom ? 0.4f : 0.95f, bloom ? 0.4f : 0.95f);

            // 光束偏离波心，径向偏移才有垂直分量。通道组始终保留几何，由渲染调度控制可见性。
            Place(Beam, beam, 0f, 0.33f, 0.5f, 5.2f, 0.095f);
            Place(Shockwave, beam || protection || group == LayeredLabGroup.Camera, 0f, 0f, -0.45f, 4.4f, 4.4f);

            // 柱体半径 0.42，软交界时柱面距火球平面最近 0.04，落在 0.4 的淡出区间内。
            float z = protection || selection.Foreground ? -1.5f : selection.SoftEdge ? 0.46f : 1.6f;
            Place(Pillar, protection || occlusion, -0.32f, 0f, z, 0.84f, 2.6f, 0.84f);
        }

        static void Place(GameObject obj, bool visible, float x, float y, float z, float width, float height, float depth = 1f)
        {
            obj.transform.position = new Vector3(x, y, z);
            obj.transform.localScale = new Vector3(width, height, depth);
            obj.SetActive(visible);
        }

        internal void Release()
        {
            Object.Destroy(reference);
            Object.Destroy(radial);
        }
    }
}
