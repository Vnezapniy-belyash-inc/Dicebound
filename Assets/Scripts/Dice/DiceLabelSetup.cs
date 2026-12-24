using UnityEngine;

/// <summary>
/// Shared label material setup for local and network dice.
/// Uses Resources.Load so the FontFaceUnlit shader is included in builds.
/// </summary>
public static class DiceLabelSetup
{
    private const string FontMaterialPath = "DiceFontMaterial";
    private const float AlphaCutoff = 0.1f;

    private static Material _fontTemplate;

    public static void ApplyLabelMaterial(MeshRenderer renderer, Color textColor)
    {
        if (renderer == null) return;

        if (_fontTemplate == null)
        {
            _fontTemplate = Resources.Load<Material>(FontMaterialPath);
            if (_fontTemplate == null)
                Debug.LogError($"[DiceLabelSetup] Material '{FontMaterialPath}' not found in Resources.");
        }

        Texture fontTexture = renderer.sharedMaterial != null ? renderer.sharedMaterial.mainTexture : null;

        if (_fontTemplate != null)
        {
            var labelMat = new Material(_fontTemplate);
            if (fontTexture != null)
                labelMat.mainTexture = fontTexture;
            labelMat.color = textColor;
            labelMat.SetFloat("_Cutoff", AlphaCutoff);
            renderer.sharedMaterial = labelMat;
            return;
        }

        // Fallback: built-in cutout shader (included in Always Included Shaders)
        Shader cutout = Shader.Find("Unlit/Transparent Cutout");
        if (cutout == null) return;

        var fallback = new Material(cutout);
        if (fontTexture != null)
            fallback.mainTexture = fontTexture;
        fallback.color = textColor;
        fallback.SetFloat("_Cutoff", AlphaCutoff);
        fallback.renderQueue = 2450;
        renderer.sharedMaterial = fallback;
    }

    // On a regular tetrahedron each vertex is opposite one face and belongs to the other three.
    private static Vector3 Vertex(DieFaceData opposite) => -3f * opposite.center;

    internal static int ReadResult(DieType type, DieFaceData[] faces, Quaternion rotation)
    {
        float highest = float.NegativeInfinity;
        int value = -1;
        foreach (var face in faces)
        {
            var axis = type == DieType.d4 ? Vertex(face) : face.normal;
            float height = (rotation * axis).y;
            if (height <= highest) continue;
            highest = height;
            value = face.value;
        }
        return type == DieType.d10 && value == 0 ? 10 : value;
    }

    internal static int Percentile(int tens, int units)
    {
        int result = tens + units % 10;
        return result == 0 ? 100 : result;
    }

    internal static MeshRenderer[] Create(Transform parent, DieType type, DieFaceData[] faces,
        float offset, int fontSize, Color color)
    {
        bool tetra = type == DieType.d4;
        bool ten = type is DieType.d10 or DieType.d100;
        var labels = new MeshRenderer[faces.Length * (tetra ? 3 : 1)];
        int index = 0;
        for (int i = 0; i < faces.Length; i++)
        {
            var face = faces[i];
            if (tetra)
            {
                for (int j = 0; j < faces.Length; j++)
                {
                    if (i == j) continue;
                    var tip = Vertex(faces[j]);
                    Add(faces[j].value.ToString(), Vector3.Lerp(face.center, tip, .53f),
                        tip - face.center, .031f);
                }
            }
            else
            {
                string text = type == DieType.d100 ? face.value.ToString("D2") : face.value.ToString();
                if (type == DieType.d10 && face.value is 6 or 9) text += ".";
                var up = ten ? Vector3.up * Mathf.Sign(face.center.y) : Vector3.up;
                Add(text, face.center, up, ten ? .037f : .04f);
            }

            void Add(string text, Vector3 position, Vector3 up, float size)
            {
                var label = new GameObject("FaceLabel" + index);
                label.transform.SetParent(parent, false);
                label.transform.localPosition = position + face.normal * Mathf.Min(.004f, offset);
                if (Vector3.Cross(up, face.normal).sqrMagnitude < .00001f) up = Vector3.forward;
                label.transform.localRotation = Quaternion.LookRotation(-face.normal, up);
                var tm = label.AddComponent<TextMesh>();
                tm.text = text;
                tm.fontSize = fontSize;
                tm.color = color;
                tm.anchor = TextAnchor.MiddleCenter;
                tm.alignment = TextAlignment.Center;
                tm.characterSize = size;
                var renderer = label.GetComponent<MeshRenderer>();
                labels[index++] = renderer;
                ApplyLabelMaterial(renderer, color);
            }
        }
        return labels;
    }

    public static void UpdateBackFaceVisibility(
        MeshRenderer[] faceRenderers,
        DieFaceData[] faces,
        Transform dieTransform,
        Camera camera)
    {
        if (faceRenderers == null || faces == null || dieTransform == null || camera == null)
            return;

        if (faces.Length == 0) return;
        int perFace = faceRenderers.Length / faces.Length;
        if (perFace == 0) return;
        Vector3 camPos = camera.transform.position;
        for (int i = 0; i < faceRenderers.Length; i++)
        {
            if (faceRenderers[i] == null) continue;
            Vector3 worldNormal = dieTransform.TransformDirection(faces[i / perFace].normal);
            Vector3 toCamera = (camPos - dieTransform.TransformPoint(faces[i / perFace].center)).normalized;
            faceRenderers[i].enabled = Vector3.Dot(worldNormal, toCamera) > 0f;
        }
    }
}
