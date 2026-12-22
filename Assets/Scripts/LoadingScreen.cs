using System.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Breakthrough
{
    /// <summary>
    /// The screen you see when the game starts: the title and its age advisory on black, then the world fades in.
    /// It works in a headset as well as on a monitor: for a moment the camera draws nothing but a panel in front of you.
    /// </summary>
    [DisallowMultipleComponent]
    public class LoadingScreen : MonoBehaviour
    {
        [System.Serializable]
        public struct Line
        {
            public string text;
            [Tooltip("Texels per dot: how big the line is.")]
            public int size;
            public Color32 color;
            [Tooltip("Draw a box around this line and the ones below it that are also boxed.")]
            public bool boxed;
        }

        [SerializeField] Camera eye;
        [Tooltip("An unlit material; the panel's text is drawn into its base map.")]
        [SerializeField] Material panelMaterial;
        [Tooltip("Optional: a darkening Volume faded out as the world appears.")]
        [SerializeField] Volume fadeVolume;
        [SerializeField] Line[] lines;
        [SerializeField] float holdSeconds = 5f;
        [SerializeField] float textFadeSeconds = 0.8f;
        [SerializeField] float worldFadeSeconds = 1.5f;
        [Tooltip("How far in front of your eyes the panel floats, and how wide it is, in metres.")]
        [SerializeField] float distance = 1.2f;
        [SerializeField] float width = 1.4f;

        const int Layer = 31;   // an unnamed layer only the panel uses
        static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        public bool Showing { get; private set; }

        IEnumerator Start()
        {
            if (eye == null) eye = Camera.main;
            if (eye == null || panelMaterial == null) yield break;
            Showing = true;

            var texture = Paint();
            var material = new Material(panelMaterial) { name = "Loading Panel" };
            material.SetTexture(BaseMapId, texture);
            material.SetColor(BaseColorId, Color.white);
            var panel = GameObject.CreatePrimitive(PrimitiveType.Quad);
            panel.name = "Loading Panel";
            Destroy(panel.GetComponent<Collider>());
            panel.layer = Layer;
            panel.transform.SetParent(eye.transform, false);
            panel.transform.localPosition = new Vector3(0f, 0f, distance);
            panel.transform.localRotation = Quaternion.identity;
            panel.transform.localScale = new Vector3(width, width * texture.height / texture.width, 1f);
            var renderer = panel.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;

            // Only the panel, on black, with none of the world's post-processing over it.
            int mask = eye.cullingMask;
            var clear = eye.clearFlags;
            var background = eye.backgroundColor;
            var cameraData = eye.GetComponent<UniversalAdditionalCameraData>();
            bool post = cameraData != null && cameraData.renderPostProcessing;
            eye.cullingMask = 1 << Layer;
            eye.clearFlags = CameraClearFlags.SolidColor;
            eye.backgroundColor = Color.black;
            if (cameraData != null) cameraData.renderPostProcessing = false;

            yield return new WaitForSecondsRealtime(holdSeconds);
            for (float t = 0f; t < textFadeSeconds; t += Time.unscaledDeltaTime)
            {
                material.SetColor(BaseColorId, Color.white * (1f - t / textFadeSeconds));
                yield return null;
            }

            // The world comes back dark and fades in.
            if (fadeVolume != null) fadeVolume.weight = 1f;
            eye.cullingMask = mask;
            eye.clearFlags = clear;
            eye.backgroundColor = background;
            if (cameraData != null) cameraData.renderPostProcessing = post;
            Destroy(panel);
            Destroy(material);
            Destroy(texture);
            for (float t = 0f; t < worldFadeSeconds && fadeVolume != null; t += Time.unscaledDeltaTime)
            {
                fadeVolume.weight = 1f - t / worldFadeSeconds;
                yield return null;
            }
            if (fadeVolume != null) fadeVolume.weight = 0f;
            Showing = false;
        }

        // Lines of dot-matrix text, centred, top to bottom, with a box round the boxed ones.
        Texture2D Paint()
        {
            const int W = 1024, H = 512;
            var px = new Color32[W * H];
            DotMatrixFont.Fill(px, W, H, 0, 0, W, H, new Color32(0, 0, 0, 255));
            int total = 0;
            foreach (var l in lines) total += DotMatrixFont.Height * l.size + l.size * 4;
            int y = (H - total) / 2, boxTop = -1, boxBottom = -1, boxWide = 0;
            Color32 boxColor = new Color32(200, 30, 30, 255);
            foreach (var l in lines)
            {
                int wide = DotMatrixFont.DotsWide(l.text) * l.size;
                DotMatrixFont.Draw(px, W, H, l.text, (W - wide) / 2, y, l.size, Mathf.Max(1, l.size / 5), l.color);
                if (l.boxed)
                {
                    if (boxTop < 0) { boxTop = y - l.size * 2; boxColor = l.color; }
                    boxBottom = y + DotMatrixFont.Height * l.size + l.size * 2;
                    boxWide = Mathf.Max(boxWide, wide);
                }
                y += DotMatrixFont.Height * l.size + l.size * 4;
            }
            if (boxTop >= 0)
            {
                int left = (W - boxWide) / 2 - 24, right = (W + boxWide) / 2 + 24, t = 4;
                DotMatrixFont.Fill(px, W, H, left, boxTop, right - left, t, boxColor);
                DotMatrixFont.Fill(px, W, H, left, boxBottom - t, right - left, t, boxColor);
                DotMatrixFont.Fill(px, W, H, left, boxTop, t, boxBottom - boxTop, boxColor);
                DotMatrixFont.Fill(px, W, H, right - t, boxTop, t, boxBottom - boxTop, boxColor);
            }
            var tex = new Texture2D(W, H, TextureFormat.RGBA32, true) { name = "Loading Text", filterMode = FilterMode.Trilinear, anisoLevel = 4, wrapMode = TextureWrapMode.Clamp };
            tex.SetPixels32(px);
            tex.Apply(true, false);
            return tex;
        }
    }
}
