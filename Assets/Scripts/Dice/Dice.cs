using System;
using UnityEngine;

[RequireComponent(typeof(Rigidbody))]
[RequireComponent(typeof(MeshFilter))]
[RequireComponent(typeof(MeshRenderer))]
public class Dice : MonoBehaviour, IDice
{
    public Rigidbody Rigidbody => _rb;
    void IDice.StartRoll() => StartRolling();
    [Header("Физика")]
    public float stopThreshold = 0.15f;
    [Header("Отображение")]
    public float textOffset = 0.02f;
    public int fontSize = 48;
    public Color textColor = Color.black;

    public DieType DieType { get; private set; }
    public int Result { get; private set; } = -1;
    public bool IsRolling { get; set; }
    public bool HasResult { get; private set; }
    public event Action<Dice> OnResultReady;

    public void StartRolling()
    {
        IsRolling = true;
        HasResult = false;
        Result = -1;
        _settleTimer = 0f;
    }

    private Rigidbody _rb;
    private DieFaceData[] _faces;
    private MeshRenderer[] _faceRenderers;
    private Camera _cam;
    private float _settleTimer;

    public void Initialize(DieType type)
    {
        DieType = type;
        var (mesh, faces) = DieMeshGenerator.Generate(type);
        _faces = faces;
        GetComponent<MeshFilter>().sharedMesh = DiceFinish.Visual(type, mesh, faces);

        var renderer = GetComponent<MeshRenderer>();
        Shader urpLit = Shader.Find("Universal Render Pipeline/Lit");
        if (urpLit != null)
        {
            Material mat = new Material(urpLit);
            mat.color = new Color(0.85f, 0.15f, 0.12f);
            mat.SetFloat("_Smoothness", .56f);
            mat.SetFloat("_Metallic", 0f);
            mat.SetInt("_Cull", 2);
            renderer.material = mat;
        }

        MeshCollider mc = GetComponent<MeshCollider>();
        if (mc == null) mc = gameObject.AddComponent<MeshCollider>();
        mc.sharedMesh = mesh;
        mc.convex = true;
        DiceMotion.Configure(mc);

        _rb = GetComponent<Rigidbody>();
        _rb.useGravity = true;
        _rb.mass = 0.3f;
        _rb.angularDamping = 0.3f;
        DiceMotion.ConfigureSleep(_rb, type);
        _rb.linearDamping = 0.2f;
        _rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;

        CreateFaceLabels();
        gameObject.AddComponent<DiceHighlight>();
        gameObject.AddComponent<DiceContactShadow>();
    }

    void CreateFaceLabels()
    {
        if (_faces == null) return;
        for (int i = transform.childCount - 1; i >= 0; i--)
        {
            Transform child = transform.GetChild(i);
            if (child.name.StartsWith("FaceLabel"))
                Destroy(child.gameObject);
        }

        _faceRenderers = DiceLabelSetup.Create(transform, DieType, _faces, textOffset, fontSize, textColor);
        _cam = Camera.main;
    }

    private void OnDestroy() => DiceFinish.Release(gameObject);

    private void FixedUpdate() => DiceMotion.Gravity(_rb, DieType);

    void Update()
    {
        // Скрываем цифры на задних гранях
        DiceLabelSetup.UpdateBackFaceVisibility(_faceRenderers, _faces, transform, _cam);

        // Физика — проверка остановки
        if (!IsRolling || HasResult) return;
        if (_rb == null) return;

        bool isSettled = _rb.linearVelocity.magnitude < stopThreshold
                      && _rb.angularVelocity.magnitude < stopThreshold;

        if (isSettled)
        {
            _settleTimer += Time.deltaTime;
            if (DiceMotion.ReadyToRead(DieType, _faces, _rb.rotation, _settleTimer)) DetermineResult();
        }
        else
        {
            _settleTimer = 0f;
        }
    }

    void DetermineResult()
    {
        if (_faces == null || _faces.Length == 0) return;
        Result = DiceLabelSetup.ReadResult(DieType, _faces, transform.rotation);
        HasResult = true;
        IsRolling = false;
        OnResultReady?.Invoke(this);
    }
}
