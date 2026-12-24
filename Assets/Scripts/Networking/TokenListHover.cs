using UnityEngine;
using UnityEngine.EventSystems;

public sealed class TokenListHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IScrollHandler
{
    private string _tokenId;
    private int _sceneVersion;
    internal TokenController Target { get; private set; }

    internal static void Bind(GameObject row, string tokenId)
    {
        if (!string.IsNullOrEmpty(tokenId)) row.AddComponent<TokenListHover>()._tokenId = tokenId;
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        var token = TokenController.FindSceneToken(_tokenId);
        if (token == null || !token.IsSpawned || !token.IsVisibleToLocalPlayer) return;
        Target = token;
        _sceneVersion = TokenController.FormationSceneVersion;
        TokenController.SetHoveredListRow(this);
    }

    public void OnPointerExit(PointerEventData eventData) => Clear();

    public void OnScroll(PointerEventData eventData)
    {
        Clear();
        if (transform.parent != null)
            ExecuteEvents.ExecuteHierarchy(transform.parent.gameObject, eventData, ExecuteEvents.scrollHandler);
    }

    private void Update()
    {
        if (Target != null && (!Target.IsSpawned || !Target.IsVisibleToLocalPlayer ||
            _sceneVersion != TokenController.FormationSceneVersion)) Clear();
    }

    private void OnDisable() => Clear();

    private void Clear()
    {
        TokenController.ClearHoveredListRow(this);
        Target = null;
    }
}
