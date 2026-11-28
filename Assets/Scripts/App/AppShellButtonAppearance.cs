using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// The existing Button still owns navigation and activation. This component
// animates its label and decorative edge without moving the hit area.
internal sealed class AppShellButtonAppearance : MonoBehaviour, IPointerEnterHandler,
    IPointerExitHandler, IPointerDownHandler, IPointerUpHandler, ISelectHandler, IDeselectHandler
{
    private Button button;
    private Image edge;
    private Image glow;
    private Image fill;
    private TMP_Text label;
    private Vector3 labelScale;
    private Color restEdge;
    private Color focusColor;
    private bool hovered, pressed, focused;
    private float emphasis, pressAmount;

    internal void Configure(Button control, Image face, Image border, Image halo, TMP_Text text, Color borderColor, Color accent)
    {
        button = control;
        fill = face;
        edge = border;
        glow = halo;
        label = text;
        labelScale = label != null ? label.transform.localScale : Vector3.one;
        restEdge = borderColor;
        focusColor = accent;
    }

    public void OnPointerEnter(PointerEventData data) => hovered = data.pointerId < 0;
    public void OnPointerExit(PointerEventData data) { hovered = false; pressed = false; }
    public void OnPointerDown(PointerEventData data) => pressed = data.button == PointerEventData.InputButton.Left;
    public void OnPointerUp(PointerEventData data) => pressed = false;
    public void OnSelect(BaseEventData data) => focused = !(data is PointerEventData);
    public void OnDeselect(BaseEventData data) => focused = false;

    private void OnDisable()
    {
        hovered = pressed = focused = false;
        emphasis = pressAmount = 0f;
        if (label != null) label.transform.localScale = labelScale;
        if (edge != null) edge.color = restEdge;
        if (glow != null) glow.color = Color.clear;
    }

    private void LateUpdate()
    {
        if (button == null) return;
        bool enabledInput = button.IsInteractable();
        bool selected = fill.color.r > .55f && fill.color.b < .55f && fill.color.g > .4f;
        float target = enabledInput && (hovered || focused || pressed) ? 1f : 0f;
        emphasis = Mathf.MoveTowards(emphasis, target, Time.unscaledDeltaTime * 11f);
        pressAmount = Mathf.MoveTowards(pressAmount, enabledInput && pressed ? 1f : 0f,
            Time.unscaledDeltaTime * 17f);

        Color accent = selected ? AppShellSkin.WarmAccent : focusColor;
        Color border = selected ? accent : restEdge;
        SetColor(edge, enabledInput ? Color.Lerp(border, accent, emphasis) :
            new Color(restEdge.r, restEdge.g, restEdge.b, .27f));
        SetColor(glow, new Color(accent.r, accent.g, accent.b,
            enabledInput ? emphasis * .34f + (selected ? .16f : 0f) : 0f));
        if (label != null)
        {
            Vector3 scale = labelScale * (1f - .035f * pressAmount);
            if (label.transform.localScale != scale) label.transform.localScale = scale;
        }
    }

    private static void SetColor(Image image, Color value)
    {
        if (image.color != value) image.color = value;
    }
}
