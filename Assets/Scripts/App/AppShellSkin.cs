using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

// Presentation for the AppShell. Apply it to the authored controls and to each
// modal when it is first constructed, retaining the original control objects.
internal sealed class AppShellSkin
{
    internal static readonly Color Accent = new Color32(112, 226, 252, 255);
    internal static readonly Color WarmAccent = new Color32(255, 202, 117, 255);
    private static readonly Color Foreground = new Color32(238, 246, 255, 255);
    private static readonly Color MutedText = new Color32(163, 192, 218, 255);
    private static readonly Color Surface = new Color32(15, 33, 55, 250);
    private static readonly Color DeepSurface = new Color32(10, 24, 42, 250);
    private static readonly Color ButtonSurface = new Color32(24, 49, 76, 255);
    private static readonly Color ActionSurface = new Color32(21, 79, 105, 255);
    private static readonly Color DeckActionSurface = new Color32(91, 64, 28, 255);
    private static readonly Color OnlineActionSurface = new Color32(100, 36, 52, 255);
    private static readonly Color OnlineAccent = new Color32(255, 147, 161, 255);
    private static readonly Color QuietEdge = new Color32(153, 196, 221, 123);
    private static readonly Color ActionEdge = new Color32(118, 222, 246, 200);
    private static Sprite rounded, edge, halo, backdrop, gear, duel, link, cards;
    private static Sprite roundFace, roundEdge, roundHalo, favoriteOutline, favoriteFilled;

    private readonly MonoBehaviour owner;
    private readonly HashSet<GameObject> styled = new HashSet<GameObject>();
    private Coroutine pageFade, modalFade;

    internal AppShellSkin(MonoBehaviour owner, RectTransform frame)
    {
        this.owner = owner;
        EnsureSprites();
        Image background = frame.GetComponent<Image>();
        if (background != null && background.sprite != null)
            background.color = new Color32(142, 172, 203, 255);
        Image shade = frame.Find("BackgroundShade")?.GetComponent<Image>();
        if (shade == null)
        {
            shade = Overlay(frame, "AppShellBackdrop", backdrop, Color.white, 0);
            shade.transform.SetAsFirstSibling();
        }
        shade.sprite = backdrop;
        shade.type = Image.Type.Simple;
        shade.color = Color.white;
        shade.raycastTarget = false;
    }

    internal void Prepare(GameObject screen, bool modal)
    {
        if (screen == null || !styled.Add(screen)) return;
        if (modal)
            StyleSurface(screen.GetComponent<Image>(), Surface);
        StyleScreen(screen.transform);
        foreach (Image image in screen.GetComponentsInChildren<Image>(true))
            if (image.sprite == null && IsSurface(image.name) && image.GetComponent<Selectable>() == null)
                StyleSurface(image, DeepSurface);
        foreach (TMP_InputField field in screen.GetComponentsInChildren<TMP_InputField>(true))
            StyleInput(field);
        foreach (Slider slider in screen.GetComponentsInChildren<Slider>(true))
            StyleSlider(slider);
        foreach (Button button in screen.GetComponentsInChildren<Button>(true))
            if (!button.name.StartsWith("Card_", StringComparison.Ordinal))
                StyleButton(button, screen.name);
        foreach (TMP_Text text in screen.GetComponentsInChildren<TMP_Text>(true))
            if (text.GetComponentInParent<CardView>(true) == null)
                GrowSmallLabel(text);
    }

    internal void AnimateOpening(GameObject screen, bool modal)
    {
        if (!screen.activeInHierarchy) return;
        if (modal)
            RestartFade(screen, ref modalFade);
        else
            RestartFade(screen, ref pageFade);
    }

    private void RestartFade(GameObject screen, ref Coroutine activeFade)
    {
        if (activeFade != null) owner.StopCoroutine(activeFade);
        CanvasGroup group = screen.GetComponent<CanvasGroup>() ?? screen.AddComponent<CanvasGroup>();
        activeFade = owner.StartCoroutine(Fade(group));
    }

    private static IEnumerator Fade(CanvasGroup group)
    {
        const float seconds = .16f;
        for (float elapsed = 0f; elapsed < seconds; elapsed += Time.unscaledDeltaTime)
        {
            if (group == null) yield break;
            group.alpha = Mathf.SmoothStep(.7f, 1f, elapsed / seconds);
            yield return null;
        }
        if (group != null) group.alpha = 1f;
    }

    private static bool IsSurface(string name) => name == "CatalogDrawer" || name == "FilterToolbar" ||
        name == "HistoryViewport" || name == "DeckViewport" || name == "Header" || name == "TopRail";

    private static void StyleScreen(Transform screen)
    {
        TMP_Text heading = (screen.Find("Title") ?? screen.Find("HomeTitle"))?.GetComponent<TMP_Text>();
        if (heading != null)
        {
            heading.color = Foreground;
            heading.fontStyle |= FontStyles.Bold;
            RectTransform line = Overlay(heading.transform, "HeadingAccent", rounded, Accent, 0).rectTransform;
            line.anchorMin = new Vector2(.43f, 0f);
            line.anchorMax = new Vector2(.57f, 0f);
            line.offsetMin = new Vector2(0, -8);
            line.offsetMax = new Vector2(0, -3);
        }

        switch (screen.name)
        {
            case "MainMenu": StyleHome(screen, heading); break;
            case "GuestEntry":
                Plate(screen, "EntrySurface", 55, 245, 970, 1010, DeepSurface);
                SetTextColor(screen, "Subtitle", Accent);
                TMP_Text guestHint = screen.Find("Hint")?.GetComponent<TMP_Text>();
                if (guestHint != null)
                {
                    guestHint.text = "Your guest name is saved on this device.";
                    guestHint.color = MutedText;
                }
                break;
            case "Settings":
                Plate(screen, "AudioSurface", 55, 340, 970, 880, Surface);
                StyleSettingsActions(screen);
                TMP_Text hint = screen.Find("AudioHint")?.GetComponent<TMP_Text>();
                if (hint != null)
                {
                    hint.text = "Volume settings are saved on this device.";
                    hint.color = MutedText;
                }
                break;
            case "Profile":
                Plate(screen, "ProfileSurface", 55, 198, 970, 685, Surface);
                SetTextColor(screen, "HistoryTitle", Foreground);
                SetTextColor(screen, "LocalIdentity", MutedText);
                break;
            case "DeckBuilder":
                SetTextColor(screen, "Heading", Foreground);
                SetTextColor(screen, "DeckCount", Accent);
                break;
            case "PvpRoomPanel":
                Plate(screen, "RoomCodeSurface", 175, 192, 590, 116, DeepSurface);
                SetTextColor(screen, "RoomCode", Accent);
                break;
            case "DuelOpeningPicker":
                Plate(screen, "OpeningResultSurface", 50, 156, 840, 244, DeepSurface);
                break;
            case "DuelDeckPicker":
            case "PvpHistory":
                SetTextColor(screen, "Status", MutedText);
                break;
        }
    }

    private static void StyleHome(Transform screen, TMP_Text heading)
    {
        Plate(screen, "HomeHero", 62, 274, 956, 440, new Color32(13, 29, 50, 210));
        if (heading != null)
        {
            Place(heading.rectTransform, 110, 328, 860, 214);
            heading.text = "2D STRATEGIC\nCARD GAME";
            heading.fontSize = 78;
            heading.lineSpacing = -8;
        }
        Move(screen, "PlayerName", 110, 556, 860, 58);
        SetTextColor(screen, "PlayerName", MutedText);
        Move(screen, "SelectedDeck", 110, 630, 860, 57);
        SetTextColor(screen, "SelectedDeck", Accent);
        Move(screen, "DeckBuilding", 86, 810, 908, 156);
        Move(screen, "Pve", 86, 997, 908, 156);
        Move(screen, "Pvp", 86, 1184, 908, 156);
        Move(screen, "Profile", 260, 1410, 560, 105);
        Transform buildNote = screen.Find("BuildNote");
        if (buildNote != null) buildNote.gameObject.SetActive(false);
    }

    private static void StyleSettingsActions(Transform screen)
    {
        Transform back = screen.Find("Back");
        if (back != null) back.gameObject.SetActive(false);
        Transform confirm = screen.Find("SaveSettings");
        if (confirm == null) return;
        Place((RectTransform)confirm, 265, 1740, 550, 110);
        TMP_Text label = confirm.Find("Label")?.GetComponent<TMP_Text>();
        if (label == null) return;
        label.text = "OK";
        FitButtonLabel(label, 24);
    }

    internal static void StyleDuelButton(Button button, bool primary = false, bool destructive = false)
    {
        if (button == null) return;
        EnsureSprites();
        StyleButton(button, "", true, primary, destructive);
    }

    internal static void StyleRoundButton(Button button)
    {
        EnsureSprites();
        if (roundFace == null)
        {
            roundFace = Draw("Round Button Fill", 80, 80, Vector4.zero, (x, y) =>
                WhitePixel(Coverage(new Vector2(x, y).magnitude - 38f)));
            roundEdge = Draw("Round Button Edge", 80, 80, Vector4.zero, (x, y) =>
                WhitePixel(Coverage(Mathf.Abs(new Vector2(x, y).magnitude - 36.5f) - 1.5f)));
            roundHalo = Draw("Round Button Halo", 80, 80, Vector4.zero, (x, y) =>
                WhitePixel(Mathf.Clamp01(1f - Mathf.Abs(new Vector2(x, y).magnitude - 35f) / 5f)));
        }
        StyleButton(button, "", circular: true);
    }

    internal static void StyleDuelSurface(Image image)
    {
        if (image == null) return;
        EnsureSprites();
        StyleSurface(image, DeepSurface);
    }

    private static void StyleButton(Button button, string page,
        bool duel = false, bool duelPrimary = false, bool destructive = false, bool circular = false)
    {
        Image face = button.GetComponent<Image>();
        if (face == null || (!duel && face.sprite != null) || button.GetComponent<AppShellButtonAppearance>() != null) return;
        bool selected = !duel && face.color.r > .55f && face.color.b < .55f && face.color.g > .4f;
        bool deckEntry = page == "MainMenu" && button.name == "DeckBuilding";
        bool onlineEntry = destructive || page == "MainMenu" && button.name == "Pvp";
        bool primary = duelPrimary || IsPrimary(button.name) || deckEntry || onlineEntry;
        Color accent = deckEntry ? WarmAccent : onlineEntry ? OnlineAccent : Accent;
        Color actionFace = deckEntry ? DeckActionSurface : onlineEntry ? OnlineActionSurface : ActionSurface;
        bool difficultyEntry = false;
        if (page == "DuelModePanel")
        {
            switch (button.name)
            {
                case "Easy":
                    (actionFace, accent) = (new Color32(103, 79, 24, 255), new Color32(255, 219, 111, 255));
                    difficultyEntry = true;
                    break;
                case "Normal":
                    (actionFace, accent) = (new Color32(126, 57, 25, 255), new Color32(255, 164, 97, 255));
                    difficultyEntry = true;
                    break;
                case "Hard":
                    (actionFace, accent) = (OnlineActionSurface, OnlineAccent);
                    difficultyEntry = true;
                    break;
                case "Learned":
                    (actionFace, accent) = (new Color32(26, 79, 53, 255), new Color32(125, 228, 161, 255));
                    difficultyEntry = true;
                    break;
            }
        }
        primary |= difficultyEntry;
        bool secondary = button.name == "Back" || button.name == "Close" || button.name == "Cancel";
        face.color = selected ? face.color : primary ? actionFace : secondary ? DeepSurface : ButtonSurface;
        Slice(face, circular ? roundFace : rounded);
        if (button.targetGraphic == null) button.targetGraphic = face;
        button.transition = Selectable.Transition.ColorTint;
        button.colors = new ColorBlock
        {
            normalColor = new Color32(229, 239, 249, 255), highlightedColor = Color.white,
            selectedColor = new Color32(229, 239, 249, 255), pressedColor = new Color32(194, 221, 247, 255),
            disabledColor = new Color32(130, 153, 174, 140), colorMultiplier = 1f, fadeDuration = .1f
        };
        Color border = deckEntry || onlineEntry || difficultyEntry ? new Color(accent.r, accent.g, accent.b, ActionEdge.a) :
            primary ? ActionEdge : QuietEdge;
        Image glow = Overlay(button.transform, "ButtonGlow", circular ? roundHalo : halo, Color.clear, -6f);
        Image borderImage = Overlay(button.transform, "ButtonBorder", circular ? roundEdge : edge, border, 0);
        glow.transform.SetAsFirstSibling();
        borderImage.transform.SetSiblingIndex(1);
        TMP_Text label = button.transform.Find("Label")?.GetComponent<TMP_Text>();
        if (duel && label == null) label = button.GetComponentInChildren<TMP_Text>(true);
        if (label != null)
        {
            label.color = selected ? new Color32(12, 28, 47, 255) : Foreground;
            if (primary) label.fontStyle |= FontStyles.Bold;
        }
        if (page == "MainMenu" && label != null)
            StyleHomeButton(button.transform, label, accent);
        button.gameObject.AddComponent<AppShellButtonAppearance>()
            .Configure(button, face, borderImage, glow, label, border, accent);
    }

    private static bool IsPrimary(string name) => name == "Pve" || name == "ContinueButton" ||
        name == "Confirm" || name == "Continue" || name == "Create" || name == "Join" || name == "NewDeck" ||
        name == "Save" || name == "SaveProfile" || name == "SaveSettings" || name == "Apply";

    internal static Sprite FavoriteStar(bool favorite)
    {
        if (favorite)
        {
            if (favoriteFilled == null) favoriteFilled = DrawFavoriteStar(true);
            return favoriteFilled;
        }
        if (favoriteOutline == null) favoriteOutline = DrawFavoriteStar(false);
        return favoriteOutline;
    }

    private static Sprite DrawFavoriteStar(bool filled)
    {
        var vertices = new Vector2[10];
        for (int i = 0; i < vertices.Length; i++)
        {
            float angle = Mathf.PI * (.5f + i / 5f);
            float radius = i % 2 == 0 ? 29f : 13f;
            vertices[i] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
        }

        return Draw(filled ? "Favorite Star Filled" : "Favorite Star Outline", 64, 64, Vector4.zero, (x, y) =>
        {
            Vector2 point = new Vector2(x, y);
            bool inside = false;
            float minDistanceSquared = float.PositiveInfinity;
            for (int i = 0; i < vertices.Length; i++)
            {
                Vector2 start = vertices[i];
                Vector2 end = vertices[(i + 1) % vertices.Length];
                Vector2 segment = end - start;
                Vector2 offset = point - start;
                float projection = Mathf.Clamp01(Vector2.Dot(offset, segment) / segment.sqrMagnitude);
                minDistanceSquared = Mathf.Min(minDistanceSquared, (offset - projection * segment).sqrMagnitude);
                if ((start.y > y) != (end.y > y) && x < start.x + (y - start.y) * segment.x / segment.y)
                    inside = !inside;
            }
            float distance = Mathf.Sqrt(minDistanceSquared) * (inside ? -1f : 1f);
            float outsideCoverage = Coverage(distance);
            float insideCoverage = Coverage(distance + 2.1f);
            if (!filled) return WhitePixel(outsideCoverage - insideCoverage);
            Color color = Color.Lerp(Color.white, new Color32(255, 201, 59, 255), insideCoverage);
            color.a = outsideCoverage;
            return color;
        });
    }

    private static void StyleHomeButton(Transform button, TMP_Text label, Color accent)
    {
        if (button.name == "Profile")
        {
            FitButtonLabel(label, 18);
            return;
        }
        Sprite icon;
        switch (button.name)
        {
            case "Pve": icon = duel; label.text = "PVE DUEL MODE"; break;
            case "Pvp": icon = link; break;
            case "DeckBuilding": icon = cards; label.text = "DECK CONSTRUCTION"; break;
            case "SettingsShortcut": icon = gear; break;
            default: return;
        }
        bool settings = button.name == "SettingsShortcut";
        float size = settings ? 42 : 55;
        Image mark = Overlay(button, "ActionIcon", icon, accent, 0);
        RectTransform marker = mark.rectTransform;
        marker.anchorMin = marker.anchorMax = new Vector2(0f, .5f);
        marker.pivot = new Vector2(0f, .5f);
        marker.anchoredPosition = new Vector2(settings ? 25f : 41f, 0f);
        marker.sizeDelta = new Vector2(size, size);
        label.alignment = TextAlignmentOptions.MidlineLeft;
        FitButtonLabel(label, settings ? 83 : 134);
    }

    private static void FitButtonLabel(TMP_Text label, float left)
    {
        RectTransform text = label.rectTransform;
        text.anchorMin = Vector2.zero;
        text.anchorMax = Vector2.one;
        text.offsetMin = new Vector2(left, 0);
        text.offsetMax = new Vector2(-24, 0);
    }

    private static void StyleInput(TMP_InputField field)
    {
        Image face = field.GetComponent<Image>();
        StyleSurface(face, DeepSurface);
        CenterInputText(field.textComponent);
        if (field.placeholder is TMP_Text placeholder)
        {
            CenterInputText(placeholder);
            placeholder.color = MutedText;
        }
        field.customCaretColor = true;
        field.caretColor = Accent;
        field.selectionColor = new Color32(65, 160, 208, 118);
    }

    internal static void CenterInputText(TMP_Text text)
    {
        if (text == null) return;
        RectTransform rect = text.rectTransform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = new Vector2(18, 0);
        rect.offsetMax = new Vector2(-18, 0);
        text.margin = Vector4.zero;
        text.alignment = TextAlignmentOptions.Left;
    }

    internal static void GrowSmallLabel(TMP_Text text)
    {
        float original = text.fontSize;
        if (text.enableAutoSizing || original > 34f || original <= 0f) return;
        float increase = original < 27f ? 5f : original < 32f ? 3f : 2f;
        text.fontSizeMax = original + increase;
        text.fontSizeMin = original;
        text.enableAutoSizing = true;
    }

    internal static void GrowDuelLabel(TMP_Text text)
    {
        if (text == null || text.fontSize <= 0f) return;
        float size = text.enableAutoSizing ? text.fontSizeMax : text.fontSize;
        if (!text.enableAutoSizing) text.fontSizeMin = size;
        text.fontSizeMax = size + (size < 27f ? 5f : size < 34f ? 3f : 2f);
        text.enableAutoSizing = true;
    }

    internal static void StyleSlider(Slider slider)
    {
        EnsureSprites();
        StyleSurface(slider.GetComponent<Image>(), DeepSurface);
        Image handle = slider.handleRect?.GetComponent<Image>();
        if (handle == null) return;
        Slice(handle, rounded);
        handle.color = Accent;
        Overlay(handle.transform, "SliderRing", edge, Foreground, 1);
    }

    private static void StyleSurface(Image image, Color color)
    {
        if (image == null) return;
        Slice(image, rounded);
        image.color = color;
        Overlay(image.transform, "SurfaceEdge", edge, QuietEdge, 0).transform.SetAsFirstSibling();
    }

    private static void Plate(Transform root, string name, float x, float y, float width, float height, Color color)
    {
        Image image = Overlay(root, name, rounded, color, 0);
        Place(image.rectTransform, x, y, width, height);
        image.transform.SetAsFirstSibling();
        Overlay(image.transform, "FrameEdge", edge, QuietEdge, 0);
    }

    private static void Move(Transform root, string name, float x, float y, float width, float height)
    {
        if (root.Find(name) is RectTransform rect) Place(rect, x, y, width, height);
    }

    private static void Place(RectTransform rect, float x, float y, float width, float height)
    {
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0, 1);
        rect.anchoredPosition = new Vector2(x, -y);
        rect.sizeDelta = new Vector2(width, height);
    }

    private static void SetTextColor(Transform root, string name, Color color)
    {
        TMP_Text text = root.Find(name)?.GetComponent<TMP_Text>();
        if (text != null) text.color = color;
    }

    private static Image Overlay(Transform parent, string name, Sprite sprite, Color color, float inset)
    {
        var layer = new GameObject(name, typeof(RectTransform), typeof(CanvasRenderer), typeof(Image));
        layer.layer = parent.gameObject.layer;
        RectTransform rect = layer.GetComponent<RectTransform>();
        rect.SetParent(parent, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.one * inset;
        rect.offsetMax = -Vector2.one * inset;
        Image image = layer.GetComponent<Image>();
        image.raycastTarget = false;
        Slice(image, sprite);
        image.color = color;
        return image;
    }

    private static void Slice(Image image, Sprite sprite)
    {
        image.sprite = sprite;
        image.type = sprite.border.sqrMagnitude > 0 ? Image.Type.Sliced : Image.Type.Simple;
    }

    private static void EnsureSprites()
    {
        if (rounded != null) return;
        Vector4 corners = Vector4.one * 25;
        rounded = Draw("AppShell Rounded Fill", 80, 80, corners, (x, y) =>
            WhitePixel(Coverage(Box(x, y, 38, 38, 18))));
        edge = Draw("AppShell Rounded Edge", 80, 80, corners, (x, y) =>
            WhitePixel(Coverage(Box(x, y, 38, 38, 18)) - Coverage(Box(x, y, 35, 35, 15))));
        halo = Draw("AppShell Button Halo", 80, 80, corners, (x, y) =>
        {
            float d = Box(x, y, 31, 31, 16);
            return WhitePixel(Mathf.Clamp01(1 - Mathf.Abs(d) / 9f));
        });
        backdrop = Draw("AppShell Background Wash", 48, 84, Vector4.zero, (x, y) =>
        {
            float height = (y + 42) / 84f;
            float light = Mathf.Clamp01(1 - new Vector2((x - 8) / 38f, (y - 16) / 38f).magnitude);
            Color color = Color.Lerp(new Color32(6, 14, 27, 252), new Color32(17, 44, 68, 190),
                Mathf.Clamp01(height * .35f + light * .65f));
            return color;
        });
        gear = Draw("Settings Gear", 48, 48, Vector4.zero, (x, y) =>
        {
            float angle = Mathf.Atan2(y, x);
            float radius = new Vector2(x, y).magnitude;
            float tooth = Mathf.Cos(angle * 8f) > .5f ? 19f : 15f;
            return WhitePixel(Mathf.Min(Coverage(radius - tooth), Coverage(7.5f - radius)));
        });
        duel = Draw("Duel Swords", 48, 48, Vector4.zero, (x, y) =>
            WhitePixel(DuelGlyph(x, y)));
        link = Draw("Online Pair", 48, 48, Vector4.zero, (x, y) =>
            WhitePixel(Coverage(Mathf.Min(Mathf.Abs(new Vector2(x + 8, y - 5).magnitude - 10),
                Mathf.Abs(new Vector2(x - 8, y + 5).magnitude - 10)) - 2.1f)));
        cards = Draw("Deck Stack", 48, 48, Vector4.zero, (x, y) =>
        {
            float front = Box(x + 4, y + 3, 11, 15, 3);
            float rear = Box(x - 5, y - 3, 11, 15, 3);
            return WhitePixel(Mathf.Max(Coverage(Mathf.Abs(front + 1) - 1.3f),
                Coverage(Mathf.Abs(rear + 1) - 1.3f) * (1 - Coverage(front))));
        });
    }

    private static float DuelGlyph(float x, float y)
    {
        float first = Blade((x + y) * .7071f, (y - x) * .7071f);
        float second = Blade((y - x) * .7071f, (x + y) * .7071f);
        return Mathf.Max(first, second);
    }

    private static float Blade(float length, float width) =>
        Coverage(Mathf.Min(Box(length - 3, width, 17, 2.5f, 2), Box(length + 9, width, 2, 7, 1)));

    private static float Box(float x, float y, float width, float height, float radius)
    {
        var point = new Vector2(Mathf.Abs(x) - width + radius, Mathf.Abs(y) - height + radius);
        return new Vector2(Mathf.Max(point.x, 0), Mathf.Max(point.y, 0)).magnitude +
            Mathf.Min(Mathf.Max(point.x, point.y), 0) - radius;
    }

    private static float Coverage(float distance) => Mathf.Clamp01(.5f - distance);
    private static Color32 WhitePixel(float alpha) => new Color32(255, 255, 255, (byte)(Mathf.Clamp01(alpha) * 255));

    private static Sprite Draw(string name, int width, int height, Vector4 border, Func<float, float, Color32> sample)
    {
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
        {
            name = name, hideFlags = HideFlags.HideAndDontSave,
            filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp
        };
        var pixels = new Color32[width * height];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
                pixels[y * width + x] = sample(x + .5f - width * .5f, y + .5f - height * .5f);
        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        Sprite sprite = Sprite.Create(texture, new Rect(0, 0, width, height),
            new Vector2(.5f, .5f), 100f, 0, SpriteMeshType.FullRect, border);
        sprite.name = name;
        sprite.hideFlags = HideFlags.HideAndDontSave;
        return sprite;
    }
}
