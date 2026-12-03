using System;
using System.Linq;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

public partial class DiceUI
{
    private static readonly string[] AtlasEffectNames={"Огонь / опасность","Вода / магия","Природа / яд","Сложная местность","Тьма","Стена"};
    private RectTransform _nativeRoot, _nativeHeader, _nativeNav, _nativeRail, _nativeInitiative, _nativeToolbar;
    private RectTransform _nativeToolRow, _nativeContext, _nativePlayerContent, _nativePlayerOptions;
    private RectTransform _nativeDrawer, _nativeDrawerContent, _nativeSceneList;
    private Text _nativeSession, _nativeStatus;
    private TokenController _nativeToken;
    private Text _nativeTokenSummary;
    private bool _nativeBuiltRole, _nativeHost, _nativeMenuOpen=true, _nativeInitCollapsed;
    private bool _nativePreparation;
    private bool _nativeDiceOpen;
    private int _nativeTool, _nativeShape=1;
    private string _nativeInitKey, _nativeSceneKey;
    private float _nativeRefreshAt;
    private string _nativeDrawerKind;
    private Button[] _nativeEffects;
    private Button _nativeSceneButton, _nativePeopleButton, _nativeMenuButton, _nativeSettingsButton;
    private Button _nativeShowInitiative, _nativeInitiativeToggle, _nativeFogToggle;
    private Image _nativeFogLamp;
    private RectTransform _nativeReferenceList;
    private InputField _nativeReferenceSearch;
    private string _nativeReferenceKey;
    public bool AtlasInterfaceActive => _nativeRoot != null;
    public float AtlasLeft => _nativeHost ? 120 : _nativeMenuOpen ? 256 : 0;
    internal float MapOverlayTopPixels => _nativeToolbar != null && _nativeToolbar.gameObject.activeInHierarchy
        ? -_nativeDrawer.anchoredPosition.y * _canvas.scaleFactor : SessionHeaderPixelHeight + 10;

    private void BuildAtlasNativeUi()
    {
        _nativeRoot=AtlasUi.Node(_canvas.transform,"AtlasTable");AtlasUi.Fill(_nativeRoot);
        _nativeHeader=AtlasUi.Panel(_nativeRoot,"AtlasHeader",AtlasUi.Forest,true);
        _topBarGO=_nativeHeader.gameObject;
        _nativeNav=AtlasUi.Panel(_nativeRoot,"PlayerNavigation",AtlasUi.Forest,true);
        _nativeRail=AtlasUi.Panel(_nativeRoot,"MasterNavigation",AtlasUi.Forest,true);
        _nativePlayerContent=AtlasUi.Scroll(_nativeNav,"PlayerMenuScroll",out var navScroll,12);
        navScroll.GetComponent<Image>().sprite=null;navScroll.GetComponent<Image>().color=AtlasUi.Forest;AtlasUi.Fill((RectTransform)navScroll.transform);
        _nativeInitiative=AtlasUi.Panel(_nativeRoot,"CompactInitiative",AtlasUi.Paper);
        _nativeShowInitiative = AtlasUi.Button(_nativeRoot, "Показать инициативу", () => SetInitiativeCollapsed(false), height: 36);
        _nativeShowInitiative.name = "ShowInitiative";
        _nativeToolbar=AtlasUi.Column(_nativeRoot,"MasterToolbox",6,0);
        VttUiSkin.Surface(_nativeToolbar.gameObject.AddComponent<Image>(),AtlasUi.Paper,12,false);
        _nativeToolbar.gameObject.AddComponent<ContentSizeFitter>().verticalFit=ContentSizeFitter.FitMode.PreferredSize;
        _nativeToolRow=AtlasUi.Row(_nativeToolbar,"Tools",40,3);
        _nativeContext=AtlasUi.Column(_nativeToolbar,"ToolSettings",10,8);VttUiSkin.Surface(_nativeContext.gameObject.AddComponent<Image>(),AtlasUi.Raised,10,false);_nativeContext.gameObject.SetActive(false);

        var title = AtlasUi.Text(_nativeHeader, "Dicebound", 27, AtlasUi.Light, true);
        AtlasUi.Place(title.rectTransform, 54, 6, 146, 44);
        AtlasUi.BrandImage(_nativeHeader, "Atlas/ReferenceIcons/crest", 16, 11, 28, 34);
        _nativeStatus = AtlasUi.Text(_nativeHeader, "", 13, AtlasUi.Light, height: 36);
        AtlasUi.Place(_nativeStatus.rectTransform, 205, 10, 156, 36);
        _nativeSceneButton = AtlasUi.Button(_nativeHeader, "Сцены", NativeOpenScenes, dark: true);
        var sceneColors = _nativeSceneButton.colors;
        sceneColors.disabledColor = sceneColors.normalColor;
        _nativeSceneButton.colors = sceneColors;
        _nativeSession = _nativeSceneButton.GetComponentInChildren<Text>();
        _nativePeopleButton = AtlasUi.Button(_nativeHeader, "Участники", NativeOpenPeople, dark: true, icon: "users-round");
        _nativeMenuButton = AtlasUi.Button(_nativeHeader, "Меню", () => { _nativeMenuOpen = !_nativeMenuOpen; NativeLayout(); },
            dark: true, icon: "fa-solid--tools");
        _nativeSettingsButton = AtlasUi.Button(_nativeHeader, "", NativeOpenSettings, dark: true, icon: "settings");
        _nativeSettingsButton.name = "SessionSettings";
        if (_nativeSettingsButton.transform.Find("Icon") is RectTransform gear)
        {
            gear.anchorMin = gear.anchorMax = gear.pivot = new Vector2(.5f, .5f);
            gear.anchoredPosition = Vector2.zero;
            gear.sizeDelta = new Vector2(24, 24);
        }

        var railContent=AtlasUi.Scroll(_nativeRail,"Sections",out var railScroll,8);railScroll.GetComponent<Image>().color=AtlasUi.Forest;AtlasUi.Fill((RectTransform)railScroll.transform);
        AtlasUi.Text(railContent,"МАСТЕР",11,AtlasUi.Light,height:25);
        AtlasUi.NavButton(railContent,"Стол",()=>{NativePreparePanel();NativeLayout();},"table");
        AtlasUi.NavButton(railContent,"Сцены",NativeOpenScenes,"scenes");
        AtlasUi.NavButton(railContent,"Токены",()=>NativeOpenTokens(),"user");
        AtlasUi.NavButton(railContent,"Библиотека",()=>NativeOpenLibrary(),"book");
        AtlasUi.NavButton(railContent,"Игроки",NativeOpenPeople,"users");
        _movementRequestsButton = AtlasUi.NavButton(railContent, "Запросы", () =>
        {
            if (MovementReviewUI.PendingCount == 0) return;
            NativePreparePanel();
            MovementReviewUI.OpenRequests();
        }, "user");
        _movementRequestsText = _movementRequestsButton.GetComponentInChildren<Text>();
        _movementRequestsButton.gameObject.SetActive(false);
        _hostUnread = BuildUnreadBadge(AtlasUi.NavButton(railContent, "Журнал и чат", NativeToggleJournal, "journal"));
        RefreshUnreadBadge();
        AtlasUi.NavButton(railContent,"Выход",ShowLeaveConfirm,"exit");

        var toolIcons=new[]{"select","token","ruler","area","paint","geometry","fog","map","transitions"};
        var toolLabels=new[]{"Выбор","+ Токен","Линейка","Области","Отметки","Геометрия","Туман","Карта","Смена сцены"};
        for(int i=0;i<toolLabels.Length;i++){int index=i;var tool=AtlasUi.Button(_nativeToolRow,toolLabels[i],()=>NativeSelectTool(index),height:36,icon:toolIcons[i]);tool.transform.Find("Border").gameObject.SetActive(false);AtlasUi.ToolState(tool,i==0);}

        _nativeDrawerContent=AtlasUi.Scroll(_nativeRoot,"ContextPanel",out var drawerScroll,18);
        _nativeDrawer=(RectTransform)drawerScroll.transform;_nativeDrawer.gameObject.SetActive(false);
        var dice=AtlasUi.Row(_nativeRoot,"DiceTray",46,4);VttUiSkin.Surface(dice.gameObject.AddComponent<Image>(),AtlasUi.Forest,8,false);var diceLayout=dice.GetComponent<HorizontalLayoutGroup>();diceLayout.padding=new RectOffset(6,6,4,4);diceLayout.childForceExpandWidth=false;_bottomPanelGO=dice.gameObject;
        foreach(DieType type in new[]{DieType.d4,DieType.d6,DieType.d8,DieType.d10,DieType.d12,DieType.d20,DieType.d100}){
            var captured=type;AtlasUi.CompactDie(dice,type,()=>SpawnDie(captured));
        }
        var clearDice=AtlasUi.Button(dice,"Очистить",ConfirmDiceClear,height:38,dark:true);AtlasUi.Width(clearDice,94);
        BuildSessionFeed();
        BuildAtlasConfirmation();
        BuildTableNotice();
        var board=Application.isPlaying?GameObject.Find("GameBoard"):null;if(board!=null&&board.TryGetComponent<Renderer>(out var renderer)){var material=renderer.material;if(material.HasProperty("_BaseMap"))material.SetTexture("_BaseMap",null);if(material.HasProperty("_MainTex"))material.SetTexture("_MainTex",null);if(material.HasProperty("_DetailAlbedoMap"))material.SetTexture("_DetailAlbedoMap",null);material.DisableKeyword("_DETAIL_MULX2");material.DisableKeyword("_DETAIL_SCALED");material.color=new Color(.78f,.81f,.71f);if(material.HasProperty("_BaseColor"))material.SetColor("_BaseColor",new Color(.78f,.81f,.71f));}
        _nativeRoot.gameObject.SetActive(false);_logPanelGO.SetActive(false);_bottomPanelGO.SetActive(false);
        NativeLayout();
    }

    private void NativeBuildPlayerMenu()
    {
        AtlasUi.Clear(_nativePlayerContent);
        AtlasUi.Text(_nativePlayerContent,LobbyUI.LocalNickname,25,AtlasUi.Light,true,38);
        AtlasUi.Divider(_nativePlayerContent,"IdentityDivider");
        AtlasUi.Text(_nativePlayerContent,"НА КАРТЕ",11,AtlasUi.Light,height:24);
        AtlasUi.Button(_nativePlayerContent,"Создать токен",()=>TokenManager.Instance?.RequestSpawnToken(),dark:true,height:42,icon:"tokens");
        foreach(var item in new[]{(0,"Выбор / перемещение"),(2,"Линейка"),(3,"Области"),(4,"Отметки / ластик")}){
            int mode=item.Item1;AtlasUi.Button(_nativePlayerContent,item.Item2,()=>NativeSelectTool(mode),dark:true,height:43,icon:new[]{"select","token","ruler","area","paint"}[mode]);AtlasUi.Select(_nativePlayerContent.GetChild(_nativePlayerContent.childCount-1).GetComponent<Button>(),_nativeTool==mode,true);
            var options=AtlasUi.Column(_nativePlayerContent,"InlineOptions"+mode,8,5);
            var branch=options.gameObject.AddComponent<Image>();branch.color=new Color(.055f,.17f,.14f,.3f);branch.raycastTarget=false;
            options.gameObject.SetActive(_nativeTool==mode&&mode!=0);
            if(_nativeTool==mode&&mode!=0)NativePopulateOptions(options,mode);
        }
        AtlasUi.Text(_nativePlayerContent,"ЗА СТОЛОМ",11,AtlasUi.Light,height:25);
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN
        AtlasUi.Button(_nativePlayerContent,"Мой персонаж",NativeCharacter,dark:true,icon:"sheet");
#endif
        AtlasUi.Button(_nativePlayerContent,"Кубики",()=>{_nativeDiceOpen=!_nativeDiceOpen;NativeBuildPlayerMenu();},dark:true,icon:"dice");
        if(_nativeDiceOpen){var grid=AtlasUi.Node(_nativePlayerContent,"PlayerDice");var layout=grid.gameObject.AddComponent<GridLayoutGroup>();layout.constraint=GridLayoutGroup.Constraint.FixedColumnCount;layout.constraintCount=4;layout.cellSize=new Vector2(50,50);layout.spacing=new Vector2(6,8);AtlasUi.Height(grid,108);foreach(DieType type in new[]{DieType.d4,DieType.d6,DieType.d8,DieType.d10,DieType.d12,DieType.d20,DieType.d100}){var captured=type;AtlasUi.DiceButton(grid,type,()=>SpawnDie(captured),true);}AtlasUi.Button(_nativePlayerContent,"Убрать мои кубики…",ConfirmDiceClear,dark:true,height:32);}
        _playerUnread = BuildUnreadBadge(AtlasUi.Button(_nativePlayerContent,"Журнал и чат",NativeToggleJournal,dark:true,icon:"journal"));
        RefreshUnreadBadge();
        AtlasUi.Button(_nativePlayerContent,"Справочник",()=>NativeOpenLibrary(),dark:true,icon:"library");
        AtlasUi.Divider(_nativePlayerContent,"MenuBottomDivider");
        AtlasUi.Button(_nativePlayerContent,"Управление",() =>
        {
            NativePreparePanel();
            DisplaySettingsUI.OpenControls();
        },dark:true,icon:"help");
        AtlasUi.Button(_nativePlayerContent,"Выход",ShowLeaveConfirm,dark:true,icon:"exit");
        foreach(var button in _nativePlayerContent.GetComponentsInChildren<Button>(true)){
            if(button.transform.parent!=_nativePlayerContent)continue;
            button.transform.Find("Border")?.gameObject.SetActive(false);
            button.targetGraphic.canvasRenderer.cullTransparentMesh=false;
            var colors=button.colors;if(colors.normalColor.a<.1f)colors.normalColor=Color.clear;button.colors=colors;
            button.targetGraphic.CrossFadeColor(colors.normalColor * colors.colorMultiplier, 0f, true, true);
        }
        foreach(var name in new[]{"IdentityDivider","MenuBottomDivider"})_nativePlayerContent.Find(name).GetComponent<Image>().color=new Color(.6f,.65f,.5f,.25f);
        if(LocalControls.TokenHover)AtlasUi.Text(_nativePlayerContent,"Esc — завершить / закрыть",12,AtlasUi.Light,height:40);
    }

    private void NativeSelectTool(int tool)
    {
        SelectDefaultTool();NativeCloseDrawer();_nativeTool=tool;_nativeEffects=null;
        if(tool==1){NativeOpenTokens(true);_nativeTool=0;}
        if(tool==2)ActivateMeasurement(0);
        if(tool==3)ActivateMeasurement(_nativeShape);
        NativeRebuildContext();
    }

    private void NativeOpenMapObjects()
    {
        NativeSelectTool(0);
        ScenePropEditor.Instance?.Open();
    }

    private void NativeRebuildContext()
    {
        for(int i=0;i<_nativeToolRow.childCount;i++)AtlasUi.ToolState(_nativeToolRow.GetChild(i).GetComponent<Button>(),i==_nativeTool);
        _nativeFogToggle=null;_nativeFogLamp=null;AtlasUi.Clear(_nativeContext);_nativeContext.gameObject.SetActive(_nativeTool!=0);
        if(_nativeHost&&_nativeTool!=0)NativePopulateOptions(_nativeContext,_nativeTool);
        if(!_nativeHost)NativeBuildPlayerMenu();
    }

    private void NativePopulateOptions(Transform parent,int tool)
    {
        bool dark=!_nativeHost;Color text=dark?AtlasUi.Light:AtlasUi.Muted;
        var row=dark?AtlasUi.Column(parent,"Options",0,4):AtlasUi.Row(parent,"Options",44,8);
        void Action(string label,UnityEngine.Events.UnityAction callback)=>AtlasUi.Button(row,label,callback,dark:dark,height:42);
        if(tool==2){AtlasUi.Text(row,"Протяните от начала до цели",13,text,height:36);Action("Завершить · Esc",()=>NativeSelectTool(0));}
        if(tool==3){
            for(int i=1;i<=3;i++){int mode=i;var b=AtlasUi.Button(row,new[]{"Круг","Квадрат","Конус"}[i-1],()=>{_nativeShape=mode;ActivateMeasurement(mode);NativeRebuildContext();},height:36,dark:dark);AtlasUi.Select(b,_nativeShape==mode,dark);}
            var palette=dark?AtlasUi.Column(parent,"Palette",0,4):AtlasUi.Row(parent,"Palette",46,8);
            AtlasUi.Text(parent,"Задайте область на карте, затем выберите цвет / эффект",12,text,height:26);
            _nativeEffects=NativePalette(palette,true,dark);Action("Завершить",()=>NativeSelectTool(0));
        }
        if(tool==4){var palette=dark?AtlasUi.Column(parent,"Palette",0,8):AtlasUi.Row(parent,"Palette",46,8);_nativeEffects=NativePalette(palette,false,dark);row.SetAsLastSibling();Action("Ластик",()=>{EffectPaintTool.Instance?.Activate(-1);});Action("Очистить мои…",()=>ConfirmAction("Очистить мои отметки?","Удалятся ваши отметки на клетках.",CellMarker.ClearAllMyMarkers));Action("Завершить",()=>NativeSelectTool(0));}
        if(tool==5){
            Action("Стена",()=>SceneEditor.Instance?.Activate(SceneEditor.Tool.Wall));
            Action("Дверь",()=>SceneEditor.Instance?.Activate(SceneEditor.Tool.Door));
            Action("Открыть / закрыть",()=>SceneEditor.Instance?.Activate(SceneEditor.Tool.ToggleDoor));
            Action("Препятствие",()=>SceneEditor.Instance?.Activate(SceneEditor.Tool.Square));
            Action("Колонна",()=>SceneEditor.Instance?.Activate(SceneEditor.Tool.Column));
            Action("Стереть",()=>SceneEditor.Instance?.Activate(SceneEditor.Tool.EraseEdge));
            Action("Объекты карты", NativeOpenMapObjects);
            Action("Отменить",()=>SceneEditor.Instance?.Undo());Action("Завершить",()=>NativeSelectTool(0));
        }
        if(tool==6){
            _nativeFogToggle=AtlasUi.Button(row,"Туман",()=>{FogManager.Instance?.ToggleEnabled();NativeRefreshFogStatus();},height:42);var lamp=AtlasUi.Panel(_nativeFogToggle.transform,"StateLamp",AtlasUi.Copper);AtlasUi.Place(lamp,12,15,12,12);_nativeFogLamp=lamp.GetComponent<Image>();_nativeFogLamp.raycastTarget=false;AtlasUi.Fill(_nativeFogToggle.GetComponentInChildren<Text>().rectTransform,32,3,8,3);NativeRefreshFogStatus();Action("Раскрыть",()=>FogManager.Instance?.SetManual(1));Action("Закрыть",()=>FogManager.Instance?.SetManual(2));
            Action("Пауза",()=>FogManager.Instance?.TogglePause());Action("Глазами игроков",()=>FogManager.Instance?.TogglePreview());Action("Источник обзора",()=>FogManager.Instance?.CyclePreviewSource());Action("Отменить",GameMasterUndo.Undo);Action("Завершить",()=>NativeSelectTool(0));
        }
        if(tool==7){
            Action("Загрузить карту",OpenTexturePicker);Action("Каталог карт",()=>DmPanelUI.Instance?.OpenAtlasPage(0));
            Action("Объекты карты", NativeOpenMapObjects);
            _scaleInput=AtlasUi.Input(row,MapController.Instance!=null?MapController.Instance.CurrentScale.ToString("0.00"):"1.00","Масштаб",height:36);_scaleInput.onEndEdit.AddListener(value=>{if(float.TryParse(value.Replace(',','.'),System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var scale))MapController.Instance?.SetScale(scale);});
            Action("Поворот 90°",()=>MapController.Instance?.Rotate90());Action("Сбросить",()=>MapController.Instance?.ResetMapPosition());
            Action("Скрыть от игроков",()=>HostSceneCurtain.Instance?.ToggleCurtainOnHost());Action("Завершить",()=>NativeSelectTool(0));
        }
        if(tool==8){AtlasUi.Text(parent,"Выберите другую сцену или перенесите туда героев. Переходы связывают сцены кампании.",14,text,height:42);Action("Сцены кампании",NativeOpenScenes);Action("Настроить переход / перенос…",()=>DmPanelUI.Instance?.OpenAtlasPage(4));Action("Завершить",()=>NativeSelectTool(0));}
    }

    private void NativeRefreshFogStatus()
    {
        if(_nativeFogToggle==null)return;bool enabled=FogManager.Instance!=null&&FogManager.Instance.Enabled;
        _nativeFogToggle.GetComponentInChildren<Text>().text=enabled?"Туман включён":"Туман выключен";
        _nativeFogLamp.color=enabled?new Color(.25f,.70f,.36f):AtlasUi.Muted;
        AtlasUi.Select(_nativeFogToggle,enabled);
    }

    private Button[] NativePalette(Transform parent,bool area,bool dark)
    {
        if(dark){var grid=AtlasUi.Node(parent,"EffectColors");var layout=grid.gameObject.AddComponent<GridLayoutGroup>();layout.constraint=GridLayoutGroup.Constraint.FixedColumnCount;layout.constraintCount=2;layout.cellSize=new Vector2(101,62);layout.spacing=new Vector2(5,5);AtlasUi.Height(grid,196);parent=grid;}
        var list=new Button[CellMarker.TextureColors.Length];
        for(int i=0;i<list.Length;i++){
            int index=i;var b=AtlasUi.Button(parent,AtlasEffectNames[i],()=>{
                if(area){var mt=MeasurementTool.Instance;if(mt==null||!mt.IsLocalActive||mt.CurrentMode==MeasurementTool.Mode.Ruler||mt.GetCellsInArea().Count==0)return;mt.ApplyArea(index);_nativeTool=0;NativeRebuildContext();}
                else EffectPaintTool.Instance?.Activate(index);
            },height:dark?62:46,dark:dark);
            Color swatch=CellMarker.TextureColors[i];swatch.a=1;var sw=AtlasUi.Panel(b.transform,"Swatch",swatch);
            AtlasUi.Place(sw,dark?42:12,dark?8:14,18,18);sw.GetComponent<Image>().raycastTarget=false;
            var caption=b.GetComponentInChildren<Text>();caption.fontSize=dark?13:14;
            if(dark){caption.alignment=TextAnchor.MiddleCenter;AtlasUi.Fill(caption.rectTransform,5,28,5,4);}
            else AtlasUi.Fill(caption.rectTransform,38,4,8,4);
            b.interactable=!area;list[i]=b;
        }
        return list;
    }

    private void NativeLayout()
    {
        if(_nativeRoot==null)return;
        float headerHeight = LayoutSessionHeader();
        float left = AtlasLeft;
        _nativeNav.gameObject.SetActive(!_nativeHost && _nativeMenuOpen);
        _nativeRail.gameObject.SetActive(_nativeHost);
        foreach(var side in new[]{_nativeNav,_nativeRail}){side.anchorMin=Vector2.zero;side.anchorMax=new Vector2(0,1);side.offsetMin=Vector2.zero;side.offsetMax=new Vector2(side==_nativeRail?120:256,-headerHeight);}
        _nativeInitiative.anchorMin=new Vector2(0,1);_nativeInitiative.anchorMax=Vector2.one;_nativeInitiative.pivot=new Vector2(0,1);_nativeInitiative.offsetMin=new Vector2(left+12,-headerHeight-56);_nativeInitiative.offsetMax=new Vector2(-12,-headerHeight-10);
        _nativeInitiative.gameObject.SetActive(_nativeHost || !_nativeInitCollapsed);
        _nativeShowInitiative.gameObject.SetActive(!_nativeHost && _nativeInitCollapsed);
        PlaceHeaderRight(_nativeShowInitiative, 12, headerHeight + 10, 174);
        _nativeToolbar.gameObject.SetActive(_nativeHost);_nativeToolbar.anchorMin=new Vector2(0,1);_nativeToolbar.anchorMax=Vector2.one;_nativeToolbar.pivot=new Vector2(0,1);_nativeToolbar.offsetMin=new Vector2(left+12,-headerHeight-64);_nativeToolbar.offsetMax=new Vector2(-12,-headerHeight-64);
        var dice=(RectTransform)_bottomPanelGO.transform;dice.anchorMin=dice.anchorMax=Vector2.zero;dice.pivot=Vector2.zero;dice.anchoredPosition=new Vector2(left+16,16);dice.sizeDelta=new Vector2(470,46);
        float rightPanelTop = headerHeight + (_nativeHost ? 76 + LayoutUtility.GetPreferredHeight(_nativeToolbar)
            : _nativeInitCollapsed ? 58 : 68);
        LayoutSessionFeed(rightPanelTop);
        _nativeDrawer.anchorMin=_nativeDrawer.anchorMax=new Vector2(1,1);_nativeDrawer.pivot=new Vector2(1,1);float drawerTop=headerHeight+(_nativeHost?76+LayoutUtility.GetPreferredHeight(_nativeToolbar):71);_nativeDrawer.anchoredPosition=new Vector2(-12,-drawerTop);_nativeDrawer.sizeDelta=new Vector2(386,Mathf.Max(120,Mathf.Min(LayoutUtility.GetPreferredHeight(_nativeDrawerContent)+8,Mathf.Min(620,_nativeRoot.rect.height-drawerTop-65))));
        LayoutTableNotice(left);
        if(_nativeSceneList!=null){_nativeSceneList.gameObject.SetActive(_nativePreparation&&_nativeHost);_nativeSceneList.anchorMin=_nativeSceneList.anchorMax=new Vector2(1,1);_nativeSceneList.pivot=new Vector2(1,1);_nativeSceneList.anchoredPosition=_nativeDrawer.anchoredPosition;_nativeSceneList.sizeDelta=new Vector2(386,Mathf.Max(120,Mathf.Min(LayoutUtility.GetPreferredHeight(_nativeSceneListContent)+8,_nativeRoot.rect.height-drawerTop-65)));}
    }

    private float LayoutSessionHeader()
    {
        float width = _nativeRoot.rect.width;
        const float sceneX = 370f;
        const float minimumSceneWidth = 140f;
        float controlsWidth = _nativeHost ? 202f : 304f;
        bool wrap = width < sceneX + minimumSceneWidth + controlsWidth;
        float height = wrap ? 96f : 56f;
        _nativeHeader.anchorMin = new Vector2(0, 1);
        _nativeHeader.anchorMax = Vector2.one;
        _nativeHeader.pivot = new Vector2(.5f, 1);
        _nativeHeader.sizeDelta = new Vector2(0, height);
        _nativeHeader.anchoredPosition = Vector2.zero;

        float sceneWidth = Mathf.Clamp(width - sceneX - (wrap ? 16f : controlsWidth), 0f, 238f);
        AtlasUi.Place((RectTransform)_nativeSceneButton.transform, sceneX, 10, sceneWidth, 36);
        _nativeSceneButton.interactable = _nativeHost;
        float y = wrap ? 52f : 10f;
        PlaceHeaderRight(_nativeSettingsButton, 16, y, 38);
        _nativeMenuButton.gameObject.SetActive(!_nativeHost);
        if (!_nativeHost) PlaceHeaderRight(_nativeMenuButton, 62, y, 94);
        PlaceHeaderRight(_nativePeopleButton, _nativeHost ? 62f : 164f, y, 132);
        return height;
    }

    private static void PlaceHeaderRight(Button button, float right, float top, float width)
    {
        var rect = (RectTransform)button.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = Vector2.one;
        rect.anchoredPosition = new Vector2(-right, -top);
        rect.sizeDelta = new Vector2(width, 36f);
    }

    private static string ParticipantCountLabel(int count)
    {
        int last = count % 10;
        int lastTwo = count % 100;
        string noun = lastTwo >= 11 && lastTwo <= 14 ? "участников"
            : last == 1 ? "участник" : last >= 2 && last <= 4 ? "участника" : "участников";
        return $"{count} {noun}";
    }

    private void UpdateAtlasNativeUi()
    {
        if(_nativeRoot==null||!_nativeRoot.gameObject.activeInHierarchy)return;
        bool host=IsLocalHost();if(!_nativeBuiltRole||host!=_nativeHost){_nativeHost=host;_nativeBuiltRole=true;NativeBuildPlayerMenu();NativeLayout();}
        NativeLayout();
        RefreshTableNotice();
        UpdateFeedReadState();
        UpdateFeedScroll();
        if(GameplayInputGate.LastToolExitFrame!=Time.frameCount&&!GameplayInputGate.IsTextInputFocused&&Keyboard.current?.escapeKey.wasPressedThisFrame==true&&!IsConfirmationOpen&&!GameplayInputGate.IsModalOpen){
            if(_nativeTool!=0){NativeSelectTool(0);GameplayInputGate.MarkToolExit();}
            else AtlasCloseContext();
        }
        if(IsConfirmationOpen&&Keyboard.current?.escapeKey.wasPressedThisFrame==true&&!GameplayInputGate.IsTextInputFocused){_confirmPanel.SetActive(false);GameplayInputGate.MarkToolExit();}
        if(Time.unscaledTime<_nativeRefreshAt)return;_nativeRefreshAt=Time.unscaledTime+.15f;
        _nativeSession.text=SceneFileStore.ActiveSceneLabel+(_nativeHost?" ▾":"");
        _nativeStatus.text=(_nativeHost?"Мастер":"Игрок")+" · "+ParticipantCountLabel(PlayerColors.GetAllPlayers().Count);
        int pendingMovements = MovementReviewUI.PendingCount;
        _movementRequestsButton.gameObject.SetActive(_nativeHost && pendingMovements > 0);
        _movementRequestsText.text = "Запросы · " + pendingMovements;
        var mt=MeasurementTool.Instance;
        if(_nativeEffects!=null&&_nativeTool==3){bool ready=mt!=null&&mt.IsLocalActive&&mt.CurrentMode!=MeasurementTool.Mode.Ruler&&mt.GetCellsInArea().Count>0;foreach(var b in _nativeEffects)if(b!=null)b.interactable=ready;}
        NativeRefreshFogStatus();NativeUpdateInitiative();if(_nativeSceneList!=null&&_nativeSceneList.gameObject.activeSelf)NativeRefreshScenes();
        if(_nativeDrawerKind=="public-library"&&_nativeReferenceList!=null){string key=string.Join("|",PublicReferenceLibrary.AtlasEntries.Select(e=>e.id+e.title+e.body));if(key!=_nativeReferenceKey){_nativeReferenceKey=key;NativePopulateReferences(_nativeReferenceSearch!=null?_nativeReferenceSearch.text:"");}}
        if(_nativeToken!=null&&(!_nativeToken.IsSpawned||!_nativeToken.IsVisibleToLocalPlayer))NativeCloseDrawer();
        else if(_nativeTokenSummary!=null&&_nativeToken!=null)_nativeTokenSummary.text=_nativeToken.GetDisplayedTokenInfo();
    }

    private void BuildAtlasConfirmation()
    {
        var modal=AtlasUi.Panel(_nativeRoot,"Confirmation",new Color(.04f,.11f,.08f,.80f));AtlasUi.Fill(modal);_confirmPanel=modal.gameObject;var modalCanvas=modal.gameObject.AddComponent<Canvas>();modalCanvas.overrideSorting=true;modalCanvas.sortingOrder=100;modal.gameObject.AddComponent<GraphicRaycaster>();
        var card=AtlasUi.Column(modal,"Dialog",28,16);VttUiSkin.Surface(card.gameObject.AddComponent<Image>(),AtlasUi.Paper,12,false);
        card.anchorMin=card.anchorMax=new Vector2(.5f,.5f);card.pivot=new Vector2(.5f,.5f);card.sizeDelta=new Vector2(520,300);
        _confirmTitle=AtlasUi.Text(card,"Подтверждение",26,title:true,height:44);_confirmBody=AtlasUi.Text(card,"",16,height:110);
        var actions=AtlasUi.Row(card,"Actions",40);actions.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth=false;var cancel=AtlasUi.Button(actions,"Отмена",()=>_confirmPanel.SetActive(false),height:40);AtlasUi.Width(cancel,120);var spacer=AtlasUi.Node(actions,"Spacer");spacer.gameObject.AddComponent<LayoutElement>().flexibleWidth=1;_confirmAccept=AtlasUi.Button(actions,"Подтвердить",null,true,height:40);AtlasUi.Width(_confirmAccept,210);
        modal.gameObject.AddComponent<UiModalScope>();_confirmPanel.SetActive(false);
    }

    private void NativeOpenSettings()
    {
        NativePreparePanel();
        DisplaySettingsUI.OpenAtlas();
    }
    private void NativeDrawer(string title,string kind)
    {
        NativePreparePanel();
        _nativeToken=null;_nativeTokenSummary=null;_nativeDrawerKind=kind;AtlasUi.Clear(_nativeDrawerContent);
        AtlasUi.Heading(_nativeDrawerContent,title,NativeCloseDrawer);
        _nativeDrawer.gameObject.SetActive(true);
    }
    public void AtlasCloseContext()
    {
        NativeCloseDrawer();
        InitiativeTracker.Instance?.SetVisible(false);
        _nativePreparation=false;
        if(_nativeSceneList!=null)_nativeSceneList.gameObject.SetActive(false);
        CloseFeedImage();
        if(_logPanelGO!=null)_logPanelGO.SetActive(false);
    }
    private void NativePreparePanel(){AtlasCloseContext();DmPanelUI.Instance?.Hide();CharacterSheetUI.Instance?.SetSheetVisible(false);}
    private bool NativeToggleOff(string kind){if(_nativeDrawerKind!=kind||!_nativeDrawer.gameObject.activeSelf)return false;AtlasCloseContext();return true;}
    private void NativeToggleJournal()
    {
        bool open = _logPanelGO.activeSelf;
        if (!open && GameplayInputGate.IsModalOpen) return;
        NativePreparePanel();
        _logPanelGO.SetActive(!open);
        if (open) return;
        _feedScrollToBottom = true;
        UpdateFeedReadState();
    }

    private void NativeCloseDrawer(){if(_nativeDrawer!=null)_nativeDrawer.gameObject.SetActive(false);_nativeToken=null;_nativeDrawerKind=null;PublicReferenceLibrary.CloseAtlas();GameplayInputGate.MarkToolExit();}
    private void NativeCharacter() => CharacterSheetUI.Instance?.ToggleSheet();
    private void NativeOpenPeople(){if(NativeToggleOff("people"))return;NativeDrawer("Участники","people");foreach(var player in PlayerColors.GetAllPlayers())AtlasUi.Text(_nativeDrawerContent,player.Value,17,height:36);if(_nativeHost)AtlasUi.Button(_nativeDrawerContent,"Права игроков",()=>DmPanelUI.Instance?.OpenAtlasPage(1));}
    private void NativeOpenLibrary(){if(_nativeHost){bool open=DmPanelUI.Instance?.IsAtlasPageOpen(6)==true;NativePreparePanel();if(!open)DmPanelUI.Instance?.OpenAtlasPage(6);}else{if(NativeToggleOff("public-library"))return;PublicReferenceLibrary.OpenAtlas();}}
    private void NativeOpenTokens(bool create=false)
    {
        if(!_nativeHost){TokenManager.Instance?.RequestSpawnToken();return;}
        if(!create&&NativeToggleOff("tokens"))return;
        NativeDrawer("Токены","tokens");
        AtlasUi.Text(_nativeDrawerContent,"Имя персонажа",14,height:24);
        var name=AtlasUi.Input(_nativeDrawerContent,"","Имя персонажа");name.characterLimit=64;
        if(_nativeHost){
            var fields=AtlasUi.Row(_nativeDrawerContent,"CreationStats",68);
            var armor=AtlasUi.Column(fields,"Armor",0,3);AtlasUi.Text(armor,"КД (класс доспеха)",13,height:22);var ac=AtlasUi.Input(armor,"10",height:40);ac.contentType=InputField.ContentType.IntegerNumber;
            var health=AtlasUi.Column(fields,"Health",0,3);AtlasUi.Text(health,"ХП (hit points)",13,height:22);var hp=AtlasUi.Input(health,"0",height:40);hp.contentType=InputField.ContentType.IntegerNumber;
            AtlasUi.Button(_nativeDrawerContent,"+ Создать токен",()=>{
                if(!int.TryParse(ac.text,out int armorClass)||!int.TryParse(hp.text,out int hitPoints)||armorClass<0||armorClass>999||hitPoints<0||hitPoints>999999){ShowToolNotice("КД: 0–999; ХП: 0–999999.", TableNoticeKind.Warning);return;}
                var token=TokenManager.Instance?.CreateTokenWithStatsAsHost(name.text,false,armorClass,hitPoints);if(token!=null){ShowToolNotice("Создан: "+token.TokenName, TableNoticeKind.Success);NativeOpenTokens(true);}
            },true);
        }
        AtlasUi.Divider(_nativeDrawerContent);
        foreach(var t in UnityEngine.Object.FindObjectsByType<TokenController>(FindObjectsInactive.Exclude).Where(t=>t.IsSpawned&&t.IsVisibleToLocalPlayer)){var captured=t;AtlasUi.Button(_nativeDrawerContent,t.TokenName,()=>AtlasInspectToken(captured));}
    }
    private void NativeOpenScenes(){bool open=_nativePreparation;NativePreparePanel();_nativePreparation=!open;_nativeSceneKey=null;if(_nativeSceneList==null){var content=AtlasUi.Scroll(_nativeRoot,"ScenesBrowser",out var scroll,16);_nativeSceneList=(RectTransform)scroll.transform;_nativeSceneListContent=content;}_nativeSceneList.gameObject.SetActive(_nativePreparation);NativeRefreshScenes();NativeLayout();}
    private RectTransform _nativeSceneListContent;
    private void NativeRefreshScenes(){
        var scenes=SceneFileStore.GetCampaignScenes();string key=SceneFileStore.ActiveSceneId+string.Join("|",scenes.Select(s=>s.sceneId+s.title));if(key==_nativeSceneKey)return;_nativeSceneKey=key;
        AtlasUi.Clear(_nativeSceneListContent);AtlasUi.Heading(_nativeSceneListContent,"Сцены",()=>{_nativePreparation=false;NativeLayout();});
        var actions=AtlasUi.Row(_nativeSceneListContent,"Actions",38);AtlasUi.Button(actions,"+ Пустая",()=>{SceneFileStore.CreateEmptyScene();_nativeSceneKey=null;});AtlasUi.Button(actions,"Копировать",()=>{SceneFileStore.CreateSceneCopy();_nativeSceneKey=null;});
        for(int i=0;i<scenes.Length;i++){var scene=scenes[i];string id=scene.sceneId;var row=AtlasUi.Row(_nativeSceneListContent,"Scene "+id,54,6);row.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth=false;var choose=AtlasUi.Button(row,scene.title,()=>{SceneFileStore.SelectScene(id);_nativeSceneKey=null;},id==SceneFileStore.ActiveSceneId,height:54);choose.GetComponent<LayoutElement>().flexibleWidth=1;var remove=AtlasUi.Button(row,"Удалить сцену",()=>ConfirmAction("Удалить сцену «"+scene.title+"»?",id==SceneFileStore.ActiveSceneId?"Активная сцена будет удалена, загрузится следующая. Переходы в неё тоже будут удалены.":"Сцена и ведущие в неё переходы будут удалены. Текущий стол останется открытым.",()=>{SceneFileStore.DeleteScene(id);_nativeSceneKey=null;}),height:54);AtlasUi.Width(remove,40);var removeText=remove.GetComponentInChildren<Text>();removeText.text=scenes.Length>1?"Удалить сцену":"Последнюю сцену удалить нельзя";removeText.color=Color.clear;var icon=AtlasUi.Node(remove.transform,"TrashIcon");AtlasUi.Place(icon,10,17,20,20);var picture=icon.gameObject.AddComponent<RawImage>();picture.texture=Resources.Load<Texture2D>("Atlas/Icons/trash");picture.color=AtlasUi.Muted;picture.raycastTarget=false;remove.interactable=scenes.Length>1;}
        AtlasUi.Button(_nativeSceneListContent,"Переименовать сцену…",()=>DmPanelUI.Instance?.OpenAtlasPage(4));AtlasUi.Button(_nativeSceneListContent,"Перенести токены…",()=>DmPanelUI.Instance?.OpenAtlasPage(4));
    }
    private ScrollRect _nativeInitiativeScroll;
    private int _nativeInitiativeCurrent=-1;
    private void NativeUpdateInitiative()
    {
        if (!_nativeHost && _nativeInitCollapsed) return;
        var tracker=InitiativeTracker.Instance;if(tracker==null)return;var view=tracker.GetAtlasEntries();
        bool master=_nativeHost&&FogManager.Instance?.Preview!=true;
        string key=tracker.AtlasRound+":"+master+":"+_nativeInitCollapsed+":"+string.Join("|",view.Select(e=>e.id+":"+e.name+":"+e.initiative+":"+e.current));if(key==_nativeInitKey)return;_nativeInitKey=key;
        float previousScroll=_nativeInitiativeScroll!=null?_nativeInitiativeScroll.horizontalNormalizedPosition:0;
        int current=Array.FindIndex(view,e=>e.current);int currentId=current>=0?view[current].id:-1;
        bool reveal=_nativeInitiativeScroll==null||currentId!=_nativeInitiativeCurrent;_nativeInitiativeCurrent=currentId;
        AtlasUi.Clear(_nativeInitiative);_nativeInitiativeScroll=null;
        var row=AtlasUi.Row(_nativeInitiative,"Initiative",42,6);AtlasUi.Fill(row,8,2,8,2);
        row.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth=false;var round=AtlasUi.Text(row,"Раунд "+tracker.AtlasRound,18,title:true,height:38);AtlasUi.Width(round,98);
        if(view.Length==0||_nativeInitCollapsed){
            var empty=AtlasUi.Text(row,view.Length==0?"Бой не начат":ParticipantCountLabel(view.Length),14,AtlasUi.Muted,height:38);var layout=empty.GetComponent<LayoutElement>();layout.minWidth=0;layout.preferredWidth=0;layout.flexibleWidth=1;
        }else{
            var root=AtlasUi.Panel(row,"InitiativeOrder",Color.clear,true);root.GetComponent<Image>().canvasRenderer.cullTransparentMesh=false;
            var slot=root.gameObject.AddComponent<LayoutElement>();slot.minWidth=0;slot.preferredWidth=0;slot.flexibleWidth=1;
            var scroll=root.gameObject.AddComponent<ScrollRect>();scroll.horizontal=true;scroll.vertical=false;scroll.inertia=false;scroll.movementType=ScrollRect.MovementType.Clamped;scroll.scrollSensitivity=35;_nativeInitiativeScroll=scroll;
            var viewport=AtlasUi.Panel(root,"Viewport",Color.clear,true);AtlasUi.Fill(viewport,0,0,0,7);viewport.GetComponent<Image>().canvasRenderer.cullTransparentMesh=false;viewport.gameObject.AddComponent<RectMask2D>();
            var content=AtlasUi.Row(viewport,"AllParticipants",34,6);content.anchorMin=Vector2.zero;content.anchorMax=new Vector2(0,1);content.pivot=new Vector2(0,.5f);content.sizeDelta=Vector2.zero;content.GetComponent<HorizontalLayoutGroup>().childForceExpandWidth=false;
            content.gameObject.AddComponent<ContentSizeFitter>().horizontalFit=ContentSizeFitter.FitMode.PreferredSize;
            scroll.viewport=viewport;scroll.content=content;RectTransform active=null;
            foreach(var e in view){
                var captured=e;var chip=AtlasUi.Button(content,(e.current?"▶ ":"")+e.initiative+"  "+e.name,()=>{var token=TokenController.FindSceneToken(captured.tokenId);if(token!=null)AtlasInspectToken(token);else tracker.SetVisible(true);},e.current,height:34);
                chip.name="Participant "+e.id;AtlasUi.Width(chip,150);chip.GetComponentInChildren<Text>().fontSize=13;if(e.current)active=(RectTransform)chip.transform;
            }
            var track=AtlasUi.Panel(root,"ScrollTrack",new Color(.79f,.72f,.58f,.25f),true);track.anchorMin=Vector2.zero;track.anchorMax=new Vector2(1,0);track.pivot=Vector2.zero;track.sizeDelta=new Vector2(0,3);
            var handle=AtlasUi.Panel(track,"Handle",new Color(.66f,.46f,.27f,.65f),true);AtlasUi.Fill(handle);var bar=track.gameObject.AddComponent<Scrollbar>();bar.handleRect=handle;bar.targetGraphic=handle.GetComponent<Image>();bar.direction=Scrollbar.Direction.LeftToRight;scroll.horizontalScrollbar=bar;scroll.horizontalScrollbarVisibility=ScrollRect.ScrollbarVisibility.AutoHide;
            root.gameObject.AddComponent<AtlasScrollFocus>().Initialize(scroll,active,previousScroll,true,reveal);
        }
        if(master){var next=AtlasUi.Button(row,"Следующий ход →",tracker.NextTurn,true,height:36);next.name="NextTurn";AtlasUi.Width(next,170);next.interactable=view.Length>0;}
        var list=AtlasUi.Button(row,master?"Изменить":"Список",tracker.ToggleVisible,height:36);list.name="InitiativeList";AtlasUi.Width(list,master?105:80);
        var collapse = AtlasUi.Button(row, _nativeInitCollapsed ? "▾" : "▴",
            () => SetInitiativeCollapsed(!_nativeInitCollapsed), height: 36);
        _nativeInitiativeToggle = collapse;
        collapse.name = "ToggleInitiativeStrip";
        var caption = collapse.GetComponentInChildren<Text>();
        caption.fontSize = 22;
        caption.alignment = TextAnchor.MiddleCenter;
        AtlasUi.Fill(caption.rectTransform, 0, 2, 0, 2);
        AtlasUi.Width(collapse, 32);
    }

    private void SetInitiativeCollapsed(bool collapsed)
    {
        _nativeInitCollapsed = collapsed;
        _nativeInitKey = null;
        NativeLayout();
        NativeUpdateInitiative();
        if (!_nativeHost)
        {
            if (collapsed) _nativeShowInitiative.Select();
            else _nativeInitiativeToggle?.Select();
        }
    }

    public void AtlasInspectToken(TokenController token)
    {
        if(token==null||!token.IsSpawned||!token.IsVisibleToLocalPlayer)return;
        NativeDrawer(token.TokenName,"token");_nativeToken=token;
        NativeTokenTabs(token,0);_nativeTokenSummary=AtlasUi.Paragraph(_nativeDrawerContent,token.GetDisplayedTokenInfo(),16);
        if(token.CanEditMasterStats){
            var data=token.CaptureMasterData();var stats=AtlasUi.Row(_nativeDrawerContent,"HP and AC",44);
            var hp=AtlasUi.Input(stats,data.currentHp.ToString(),"ХП");var max=AtlasUi.Input(stats,data.maxHp.ToString(),"Максимум");var ac=AtlasUi.Input(stats,data.armorClass.ToString(),"КД");
            AtlasUi.Button(_nativeDrawerContent,"Применить ХП / КД",()=>{if(int.TryParse(hp.text,out var h)&&int.TryParse(max.text,out var m)&&int.TryParse(ac.text,out var armor)&&h>=0&&m>=h&&m<=999999&&armor>=0&&armor<=999&&token.ServerSetHealth(h,m)&&token.ServerSetArmorClass(armor)){ShowToolNotice("Параметры применены", TableNoticeKind.Success);AtlasInspectToken(token);}else ShowToolNotice("Проверьте ХП, максимум и КД.", TableNoticeKind.Warning);},true);
            AtlasUi.Button(_nativeDrawerContent,"Добавить в инициативу",()=>InitiativeTracker.Instance?.AddToken(token));
            AtlasUi.Button(_nativeDrawerContent,token.IsHidden?"Показать игрокам":"Скрыть от игроков",()=>token.RequestSetHidden(!token.IsHidden));
        }
        if (token.CanChooseSkin)
            AtlasUi.Button(_nativeDrawerContent, "Скин · " + (MimicChestSkins.Find(token.DisplayedSkinId)?.name ?? "Дерево"),
                () => AtlasChooseTokenSkin(token));
        AtlasUi.Button(_nativeDrawerContent,"Все свойства / состояния…",()=>token.OpenAtlasDetails());
    }
    private void AtlasChooseTokenSkin(TokenController token)
    {
        if (token == null || !token.IsVisibleToLocalPlayer || !token.CanChooseSkin) return;
        NativeDrawer("Скин · " + token.TokenName, "token-skins");
        _nativeToken = token;
        AtlasUi.Button(_nativeDrawerContent, "Назад к токену", () => AtlasInspectToken(token));
        foreach (var skin in MimicChestSkins.All)
        {
            if (!token.HasLocalSkin(skin.id)) continue;
            int id = skin.id;
            AtlasUi.Button(_nativeDrawerContent, skin.name, () => token.ChooseSkin(id), id == token.DisplayedSkinId);
        }
    }

    public void AtlasOpenPublicLibrary(){NativeDrawer("Справочник","public-library");_nativeReferenceSearch=AtlasUi.Input(_nativeDrawerContent,"","Поиск по записям");_nativeReferenceList=AtlasUi.Column(_nativeDrawerContent,"Entries",0,8);_nativeReferenceSearch.onValueChanged.AddListener(NativePopulateReferences);_nativeReferenceKey=null;NativePopulateReferences("");}
    private void NativePopulateReferences(string filter){if(_nativeReferenceList==null)return;AtlasUi.Clear(_nativeReferenceList);foreach(var e in PublicReferenceLibrary.AtlasEntries.Where(e=>(e.title+" "+e.body).IndexOf(filter,StringComparison.OrdinalIgnoreCase)>=0)){AtlasUi.Text(_nativeReferenceList,e.title,21,title:true,height:38);AtlasUi.Paragraph(_nativeReferenceList,e.body,15);AtlasUi.Divider(_nativeReferenceList);}}
    public void AtlasTokenDetails(TokenController token)
    {
        if(token==null||!token.IsVisibleToLocalPlayer)return;NativeDrawer(token.TokenName,"token-details");_nativeToken=token;
        bool own=token.CanEditMasterStats||!IsLocalHost()&&NetworkManager.Singleton!=null&&NetworkPermissions.CanCopyToken(NetworkManager.Singleton.LocalClientId,token);
        NativeTokenTabs(token,1);_nativeTokenSummary=AtlasUi.Paragraph(_nativeDrawerContent,token.GetDisplayedTokenInfo());
        if(own){var name=AtlasUi.Input(_nativeDrawerContent,token.TokenName,"Имя");AtlasUi.Button(_nativeDrawerContent,"Сохранить имя",()=>token.RequestRename(name.text));AtlasUi.Button(_nativeDrawerContent,"Изображение…",token.AtlasLoadPortrait);AtlasUi.Button(_nativeDrawerContent,"Копировать токен",token.RequestCopy);}
        if(token.CanEditMasterStats){
            AtlasUi.Divider(_nativeDrawerContent);AtlasUi.Text(_nativeDrawerContent,"Доступ и обзор",21,title:true,height:36);
            foreach(var p in PlayerColors.GetAllPlayers()){var id=p.Key;AtlasUi.Button(_nativeDrawerContent,"Владелец: "+p.Value,()=>token.AssignController(id));}
            AtlasUi.Button(_nativeDrawerContent,"Герой / NPC",()=>token.SetHero(!token.IsHero));
            AtlasUi.Button(_nativeDrawerContent,"Разрешить общее управление",()=>token.SetEveryoneCanMove(true));AtlasUi.Button(_nativeDrawerContent,"Только владелец и мастер",()=>token.SetEveryoneCanMove(false));
            var vision=AtlasUi.Input(_nativeDrawerContent,token.VisionFeet.ToString(),"Обзор, фт");AtlasUi.Button(_nativeDrawerContent,"Применить обзор",()=>{if(int.TryParse(vision.text,out var value))token.RequestSetVision(value);});
            var data=token.CaptureMasterData();AtlasUi.Button(_nativeDrawerContent,data.hideHp?"Открыть ХП игрокам":"Скрыть ХП",()=>{token.ServerSetMasterVisibility(!data.hideHp,data.hideConditions);AtlasTokenDetails(token);});
            AtlasUi.Button(_nativeDrawerContent,data.hideArmorClass?"Открыть КД игрокам":"Скрыть КД",()=>{token.ServerSetArmorClassVisibility(!data.hideArmorClass);AtlasTokenDetails(token);});
            AtlasUi.Button(_nativeDrawerContent,data.hideConditions?"Открыть состояния":"Скрыть состояния",()=>{token.ServerSetMasterVisibility(data.hideHp,!data.hideConditions);AtlasTokenDetails(token);});
            AtlasUi.Divider(_nativeDrawerContent);AtlasUi.Text(_nativeDrawerContent,"Состояния",21,title:true,height:36);
            foreach(var condition in TokenConditionCatalog.Ids){var id=condition;AtlasUi.Button(_nativeDrawerContent,(data.conditionIds.Contains(id)?"✓ ":"")+TokenConditionCatalog.DisplayName(id),()=>{token.ServerToggleCondition(id);AtlasTokenDetails(token);});}
            AtlasUi.Divider(_nativeDrawerContent);AtlasUi.Text(_nativeDrawerContent,"Статблок",21,title:true,height:36);AtlasUi.Button(_nativeDrawerContent,"Снять статблок",()=>token.ServerSetStatBlock(""));foreach(var block in SceneFileStore.GetStatBlocks()){var id=block.id;AtlasUi.Button(_nativeDrawerContent,block.name,()=>token.ServerSetStatBlock(id));}
        }
        if(own)AtlasUi.Button(_nativeDrawerContent,"Удалить токен…",()=>ConfirmAction("Удалить токен?","Он исчезнет у участников сессии.",token.RequestDespawn));
    }
    private void NativeTokenTabs(TokenController token,int active){var tabs=AtlasUi.Row(_nativeDrawerContent,"TokenTabs",36,3);AtlasUi.Button(tabs,"Параметры",()=>AtlasInspectToken(token),active==0,height:36);AtlasUi.Button(tabs,"Доступ",()=>AtlasTokenDetails(token),active==1,height:36);AtlasUi.Button(tabs,"Статблок",()=>AtlasTokenStatBlock(token),active==2,height:36);AtlasUi.Divider(_nativeDrawerContent,"TabsDivider");}
    private void AtlasTokenStatBlock(TokenController token){
        if(token==null||!token.IsVisibleToLocalPlayer)return;NativeDrawer(token.TokenName,"token-statblock");_nativeToken=token;NativeTokenTabs(token,2);PublicStatBlockView view=null;
        if(token.CanEditMasterStats){var data=token.CaptureMasterData();var block=Array.Find(SceneFileStore.GetStatBlocks(),b=>b.id==data.statBlockId);if(block!=null){view=JsonUtility.FromJson<PublicStatBlockView>(JsonUtility.ToJson(block));view.visibleFields=(1<<11)-1;}}
        else if(!string.IsNullOrEmpty(token.PublicStatBlockJson))view=JsonUtility.FromJson<PublicStatBlockView>(token.PublicStatBlockJson);
        if(view==null){AtlasUi.Paragraph(_nativeDrawerContent,"Статблок не назначен или не опубликован мастером.");return;}
        void Field(int mask,string label,string value){if((view.visibleFields&mask)!=0)AtlasUi.Paragraph(_nativeDrawerContent,label+value);}
        Field(StatBlockPublicFields.Name,"",view.name);Field(StatBlockPublicFields.Size,"Размер: ",view.size);Field(StatBlockPublicFields.CreatureType,"Тип: ",view.creatureType);Field(StatBlockPublicFields.Alignment,"Мировоззрение: ",view.alignment);Field(StatBlockPublicFields.ArmorClass,"КД: ",view.armorClass.ToString());Field(StatBlockPublicFields.HitPoints,"ХП: ",view.hitPoints.ToString());Field(StatBlockPublicFields.Speed,"Скорость: ",view.speed);Field(StatBlockPublicFields.Abilities,"Характеристики: ",$"{view.strength} / {view.dexterity} / {view.constitution} / {view.intelligence} / {view.wisdom} / {view.charisma}");Field(StatBlockPublicFields.ChallengeRating,"Опасность: ",view.challengeRating);Field(StatBlockPublicFields.Description,"",view.description);if((view.visibleFields&StatBlockPublicFields.Actions)!=0)foreach(var action in view.actions??Array.Empty<StatBlockPublicAction>())AtlasUi.Paragraph(_nativeDrawerContent,action.name+"\n"+action.description);
    }
}

