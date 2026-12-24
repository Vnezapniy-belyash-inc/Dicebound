using UnityEngine;
using UnityEngine.Rendering;

// Only the bevels and corner caps light up. The die and its labels keep their materials.
[RequireComponent(typeof(MeshFilter))]
public sealed class DiceHighlight : MonoBehaviour
{
    private static Material _white;
    private MeshRenderer _edges;

    public void SetHighlighted(bool selected)
    {
        if (!_edges && selected)
        {
            var mesh = DiceFinish.Rim(GetComponent<MeshFilter>().sharedMesh);
            if (!mesh) return;
            if (!_white) _white = new Material(Resources.Load<Shader>("DiceSelection"));
            var child = new GameObject("Selection edges") { layer = gameObject.layer };
            child.transform.SetParent(transform, false);
            child.AddComponent<MeshFilter>().sharedMesh = mesh;
            _edges = child.AddComponent<MeshRenderer>();
            _edges.sharedMaterial = _white;
            _edges.shadowCastingMode = ShadowCastingMode.Off;
            _edges.receiveShadows = false;
        }
        if (_edges) _edges.enabled = selected;
    }
}
