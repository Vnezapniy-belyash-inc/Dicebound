using UnityEngine;

public sealed class DiceContactShadow : MonoBehaviour
{
    private static Material _shadow;
    private static Mesh _quad;

    private NetworkDice _net;

    private void Awake()
    {
        _net = GetComponent<NetworkDice>();

        if (!_shadow)
        {
            var shader = Resources.Load<Shader>("DiceContact");
            if (shader) _shadow = new Material(shader);
        }
        if (!_quad)
        {
            _quad = new Mesh { name = "Die shadow" };
            _quad.vertices = new[] { new Vector3(-1,0,-1), new Vector3(-1,0,1),
                new Vector3(1,0,1), new Vector3(1,0,-1) };
            _quad.triangles = new[] { 0,1,2, 0,2,3 };
        }
    }

    private void LateUpdate()
    {
        if (!_shadow) return;
        var p = _net ? _net.DisplayPosition : transform.position;
        var scale = .54f + .12f * p.y;
        p.y = .014f;
        Graphics.DrawMesh(_quad, Matrix4x4.TRS(p, Quaternion.identity, Vector3.one * scale), _shadow, gameObject.layer);
    }
}
