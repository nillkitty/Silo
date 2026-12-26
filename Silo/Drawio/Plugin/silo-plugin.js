/*
 * Silo plugin for draw.io
 * ========================
 *
 * Injected by Silo (WebView2 AddScriptToExecuteOnDocumentCreated) into every document the editor view creates, BEFORE
 * draw.io's own scripts run. Options arrive as window.__SILO_PLUGIN_OPTIONS__ (see DrawioOptions.ToPluginOptions).
 *
 * How it hooks in
 *   draw.io's only long-term supported extension point is `Draw.loadPlugin(function (ui) { ... })`: the callback runs once,
 *   in the App constructor, with the EditorUi. Normally plugins are listed in the `p=` URL parameter (registry ids only) or
 *   loaded from a URL when custom plugins are allowed; Silo skips that and polls for `Draw.loadPlugin` itself.
 *   (draw.io is Apache-2.0 open source, but this API is documented only by its source and the examples under
 *   src/main/webapp/plugins -- see Drawio/PLUGIN-ARCHITECTURE.md.)
 *
 * Host <-> plugin messages
 *   plugin -> Silo : parent.postMessage(JSON.stringify({ event: 'silo.*', ... }), '*'); the Silo host page relays it.
 *   Silo -> plugin : the host page calls window.SiloPlugin.receive({ siloPlugin: true, op, requestId, ... }); the answer is
 *                    { event: 'silo.result', requestId, ok, result | error }.
 *
 * Every feature is installed inside its own guard: if one fails (draw.io changed an internal), the others still work and a
 * silo.error is reported. Features can be switched off with the options in DrawioOptions (category "Silo plugin").
 *
 * Quick map of the draw.io internals used here (all VERIFY against the pinned release if something stops working):
 *   ui.menubar.addMenu / ui.menus.put(new Menu(fn))   menu bar menus
 *   ui.actions.addAction(name, fn)                     named actions (also reachable via invokeAction)
 *   ui.menus.createPopupMenu                           context menu (wrapped)
 *   graph.getSelectionModel() mxEvent.CHANGE           selection
 *   graph.addListener(mxEvent.CLICK / DOUBLE_CLICK)    clicks
 *   ui.sidebar.addPalette(id, title, expanded, fn)     shape sidebar sections
 *   mxStencilRegistry.addStencil(name, new mxStencil)  custom shapes
 *   mxCellRenderer.defaultShapes[name].prototype.customProperties   typed Format-panel properties
 *   StyleFormatPanel.prototype.init (wrapped)          the Properties section (replaces draw.io's Property grid)
 *   DiagramStylePanel.prototype.init (wrapped)         the default diagram style (replaces the style presets)
 *   ui.formatContainer / ui.formatWidth / ui.refresh   the drag handle that resizes the Format panel
 *   ui.actions.get('editStyle').funct (replaced)       Edit Style (Ctrl+E): Silo's style editor
 *   StyleFormatPanel / ArrangePanel.prototype.init     Silo's style panels (slots, swatches, selection, flags) and toolbox
 */
(function () {
    'use strict';

    // The host page (silo-host.html) is not the editor.
    if (/silo-host\.html$/i.test(location.pathname)) return;
    if (window.SiloPlugin) return;

    var options = window.__SILO_PLUGIN_OPTIONS__ || {};
    var state = { ui: null, graph: null, menu: [], palettes: [], paletteIds: {}, contextItems: [] };

    // ---- messaging -----------------------------------------------------------------------------------------------

    function post(event, data) {
        var message = data || {};
        message.event = event;
        try {
            parent.postMessage(JSON.stringify(message), '*');
        } catch (e) { /* no host: running outside Silo */ }
    }

    function log(text) {
        if (options.debug) {
            try { console.log('[silo-plugin] ' + text); } catch (e) { }
            post('silo.log', { message: String(text) });
        }
    }

    function guard(section, fn) {
        try {
            return fn();
        } catch (e) {
            post('silo.error', { section: section, message: e && e.message ? e.message : String(e) });
            log('section "' + section + '" failed: ' + e);
            return undefined;
        }
    }

    // ---- helpers -------------------------------------------------------------------------------------------------

    function cellInfo(cell) {
        var model = state.graph.getModel();
        var attributes = {};
        var value = cell.value;
        if (value && value.attributes) {
            for (var i = 0; i < value.attributes.length; i++) {
                var a = value.attributes[i];
                attributes[a.nodeName] = a.nodeValue;
            }
        }

        return {
            id: cell.id,
            label: state.graph.getLabel(cell),
            style: cell.style || '',
            vertex: model.isVertex(cell),
            edge: model.isEdge(cell),
            attributes: attributes
        };
    }

    function getAttribute(cell, key) {
        return cell && cell.value && cell.value.getAttribute ? cell.value.getAttribute(key) : null;
    }

    function hasSiloData(cell) {
        if (!cell || !cell.value || !cell.value.attributes) return false;
        for (var i = 0; i < cell.value.attributes.length; i++)
            if (/^silo[-_]/i.test(cell.value.attributes[i].nodeName)) return true;
        return false;
    }

    function findCell(id) {
        return state.graph.getModel().getCell(id);
    }

    /** The cells below the layer of an mxGraphModel XML string (the palette template format). */
    function cellsFromXml(xml) {
        var doc = window.mxUtils.parseXml(xml);
        var codec = new window.mxCodec(doc);
        var model = new window.mxGraphModel();
        codec.decode(doc.documentElement, model);
        var layer = model.getChildAt(model.getRoot(), 0);
        var cells = [];
        for (var i = 0; i < model.getChildCount(layer); i++) cells.push(model.getChildAt(layer, i));
        return cells;
    }

    // ---- features ------------------------------------------------------------------------------------------------

    function installMenu(ui) {
        if (options.menu === false) return;

        var mxResources = window.mxResources;
        mxResources.parse('silo=Silo');

        ui.menus.put('silo', new window.Menu(function (menu, parent) {
            for (var i = 0; i < state.menu.length; i++) {
                var item = state.menu[i];
                if (item.separator) {
                    menu.addSeparator(parent);
                    continue;
                }

                (function (entry) {
                    var actionName = 'silo.' + entry.id;
                    if (!ui.actions.get(actionName))
                        ui.actions.addAction(actionName, function () { post('silo.menu', { id: entry.id }); });

                    menu.addItem(entry.label, null, function () { post('silo.menu', { id: entry.id }); }, parent, null, true);
                })(item);
            }
        }));

        // Add the menu bar entry once; its contents are rebuilt from state.menu every time it opens. draw.io keeps its
        // status area (and in some themes its buttons) at the end of the bar, and an entry added after them wraps out of
        // sight below the bar, so move it in front of them, next to Help.
        var elt = ui.menubar.addMenu('Silo', ui.menus.get('silo').funct);
        [ui.statusContainer, ui.buttonContainer].some(function (after) {
            if (elt && after && after.parentNode === elt.parentNode) {
                elt.parentNode.insertBefore(elt, after);
                return true;
            }
            return false;
        });

        // Look like draw.io's own entries (EditorUi.createMenu restyles them after addMenu; a bare addMenu entry is
        // styled as a whole bar and fills the width): copy the class of the entry now before it (Help).
        var sibling = elt && elt.previousElementSibling;
        if (elt && sibling && sibling.className) elt.className = sibling.className;
    }

    function installContextMenu(ui) {
        if (options.contextMenu === false) return;

        var original = ui.menus.createPopupMenu;
        ui.menus.createPopupMenu = function (menu, cell, evt) {
            original.apply(this, arguments);

            guard('contextMenu', function () {
                var target = cell || state.graph.getSelectionCell();
                if (!hasSiloData(target) || state.contextItems.length === 0) return;

                menu.addSeparator();
                for (var i = 0; i < state.contextItems.length; i++) {
                    (function (entry) {
                        menu.addItem(entry.label, null, function () {
                            var info = cellInfo(target);
                            post('silo.contextAction', {
                                id: entry.id,
                                cellId: info.id,
                                label: info.label,
                                style: info.style,
                                attributes: info.attributes
                            });
                        });
                    })(state.contextItems[i]);
                }
            });
        };
    }

    function installSelectionEvents(graph) {
        if (options.selectionEvents === false) return;

        graph.getSelectionModel().addListener(window.mxEvent.CHANGE, function () {
            guard('selection', function () {
                var cells = graph.getSelectionCells().map(cellInfo);
                post('silo.selection', { cells: cells });
            });
        });
    }

    function installClickEvents(graph) {
        if (options.clickEvents === false) return;

        function report(name, evt) {
            guard(name, function () {
                var cell = evt.getProperty('cell');
                if (!cell) return;

                var info = cellInfo(cell);
                var me = evt.getProperty('event');
                post(name, {
                    cellId: info.id,
                    label: info.label,
                    style: info.style,
                    attributes: info.attributes,
                    ctrl: !!(me && me.ctrlKey),
                    shift: !!(me && me.shiftKey)
                });
            });
        }

        graph.addListener(window.mxEvent.CLICK, function (sender, evt) { report('silo.click', evt); });
        graph.addListener(window.mxEvent.DOUBLE_CLICK, function (sender, evt) { report('silo.dblclick', evt); });
    }

    var paletteFunctions = {};

    function applyPalettes() {
        if (options.palettes === false || !state.ui || !state.ui.sidebar) return;

        var sidebar = state.ui.sidebar;

        // An entry is one cell made from its style, or (entry.xml) the cells of an mxGraphModel: a container with its
        // children, cells with custom attributes. VERIFY on a draw.io bump: sidebar.createVertexTemplateFromCells.
        function template(entry) {
            if (entry.xml) {
                var cells = guard('palettes.xml', function () { return cellsFromXml(entry.xml); });
                if (cells && cells.length)
                    return sidebar.createVertexTemplateFromCells(cells, entry.width, entry.height, entry.title || '', true, null, true);
            }
            return sidebar.createVertexTemplate(entry.style, entry.width, entry.height, entry.value || '', entry.title || '', true, null, true);
        }

        state.palettes.forEach(function (palette) {
            var id = 'silo-' + palette.id;

            // The palette function reads the current entries at the time the section is (re)built.
            paletteFunctions[id] = palette;

            if (!state.paletteIds[id]) {
                state.paletteIds[id] = true;
                sidebar.addPalette(id, palette.title, palette.expanded !== false, function (content) {
                    var current = paletteFunctions[id];
                    (current.entries || []).forEach(function (entry) { content.appendChild(template(entry)); });
                });
            } else if (sidebar.palettes && sidebar.palettes[id]) {
                // Already added: rebuild its content in place.
                var wrapper = sidebar.palettes[id][1];
                if (wrapper && wrapper.firstChild) {
                    while (wrapper.firstChild) wrapper.removeChild(wrapper.firstChild);
                    paletteFunctions[id].entries.forEach(function (entry) { wrapper.appendChild(template(entry)); });
                }
            }
        });
    }

    // ---- properties panel ----------------------------------------------------------------------------------------
    //
    // A Silo section in the Format panel's Style tab, put ABOVE draw.io's own Property grid (which stays, so the two can be
    // compared). It lists the typed properties draw.io knows for the selection (selection state customProperties: the shape's
    // own list plus Editor.commonVertexProperties / commonEdgeProperties), grouped by category or by where each value comes
    // from, each with an icon, with search, the style key names on request, and a reset for values set on the cell itself.
    //
    // Every row starts with its layering button: it shows how the token takes part in Silo's Copy Style / Paste Style (the two
    // toolbar buttons), and opens the token's Advanced Property Menu:
    //   Copy Style   Not included | Present values only | Include effective defaults
    //   Paste Style  Not affected | Copied styles only | Replace non-copied with default
    //   Sources      Data binding (silo-style.<key>, edit or remove) and the defaults below, each with its value for this
    //                cell; click one to set the cell to that value; drag the handles to reorder them. The order is the order
    //                "a default" is looked up in: by Replace non-copied with default, and by Use default.
    //
    // Where a value comes from (for the first selected cell):
    //   binding   a silo-style.<key> attribute on the cell (Silo's data bindings write the value)
    //   local     the key=value is in the cell's own style string
    //   current   draw.io's current default style (what new shapes get; Set as Default Style changes it)
    //   diagram   a named style the cell's style starts with (e.g. "swimlane;"), from the diagram's theme stylesheet
    //   theme     the stylesheet's default vertex / edge style
    //   config    the configured default (Graph.prototype.defaultVertexStyle / defaultEdgeStyle, from the configure handshake)
    //   factory   nothing sets it: the shape's own default (the property's defVal / getDefaultValue)
    //
    // draw.io internals used (VERIFY on a version change): StyleFormatPanel.prototype.init (wrapped, as draw.io's own
    // diagramly/Editor.js does), this.editorUi.getSelectionState().customProperties / .style / .cells, this.createPanel(),
    // the grid's table.geProperties (to find where to insert), graph.getStylesheet().styles / getDefaultVertexStyle(),
    // graph.currentVertexStyle / currentEdgeStyle, Graph.prototype.defaultVertexStyle, graph.setCellStyles,
    // graph.setAttributeForCell, FilenameDialog, Editor.*Image / Format.*Image icons and the geAdaptiveAsset class (dark
    // mode inverts those icons).

    var PROPS_VIEW_KEY   = 'silo.propertiesPanel.view';
    var PROPS_TOKENS_KEY = 'silo.propertiesPanel.tokens';

    function readStored(key, fallback) {
        try {
            var kept = JSON.parse(localStorage.getItem(key) || 'null');
            return kept === null ? fallback : kept;
        } catch (e) {
            return fallback;
        }
    }

    function writeStored(key, value) {
        try { localStorage.setItem(key, JSON.stringify(value)); } catch (e) { /* kept for this session only */ }
    }

    var propsView = (function () {
        var view = { open: true, all: false, group: 'category', names: false, layering: true, target: false, collapsed: {}, filter: '' };
        var kept = readStored(PROPS_VIEW_KEY, {});
        for (var k in view) if (kept[k] !== undefined && k !== 'filter') view[k] = kept[k];
        return view;
    })();

    function saveView() {
        var copy = {};
        for (var k in propsView) if (k !== 'filter') copy[k] = propsView[k];
        writeStored(PROPS_VIEW_KEY, copy);
    }

    // per token: { copy: 'none' | 'present' | 'effective', paste: 'none' | 'copied' | 'replace', sources: [...] }
    var tokenSettings = readStored(PROPS_TOKENS_KEY, {});

    var COPY_MODES = [
        { id: 'none', label: 'Not included', icon: 'copyImage', dim: true, tip: 'Copy Style leaves this token out' },
        { id: 'present', label: 'Present values only', icon: 'copyImage', tip: 'Copy Style takes it only when it is set on the cell itself' },
        { id: 'effective', label: 'Include effective defaults', icon: 'shadowImage', tip: 'Copy Style takes the value in effect, wherever it comes from' }
    ];

    var PASTE_MODES = [
        { id: 'none', label: 'Not affected', icon: 'lockedImage', tip: 'Paste Style never changes this token' },
        { id: 'copied', label: 'Copied styles only', icon: 'pasteImage', tip: 'Paste Style sets it when the copied style has it' },
        { id: 'replace', label: 'Replace non-copied with default', icon: 'removeFormatImage', tip: 'Paste Style sets it when copied, else puts the first default from Sources' }
    ];

    var SOURCE_LIST = {
        binding: { label: 'Data Binding', icon: 'thinDataImage', tip: 'A silo-style.<key> attribute on the cell: Silo writes the value from the bound data' },
        current: { label: 'Current Default Style', icon: 'formatImage', tip: 'What new shapes get (Set as Default Style changes it)' },
        diagram: { label: 'Diagram Default', icon: 'thinNoteImage', tip: 'A named style the cell uses, from the diagram\'s stylesheet' },
        theme: { label: 'Theme Default', icon: 'contrastImage', tip: 'The theme\'s default vertex or edge style' },
        config: { label: 'Configuration Default', icon: 'gearImage', tip: 'The default set by the editor\'s configuration' },
        factory: { label: 'Factory Default (per Shape)', icon: 'thinShapesImage', tip: 'The shape\'s own default' }
    };
    var DEFAULT_SOURCE_ORDER = ['binding', 'current', 'diagram', 'theme', 'config', 'factory'];

    // the groups when grouping by where values come from
    var SCOPES = {
        binding: { heading: 'Bound to data', icon: 'thinDataImage', order: 0 },
        local: { heading: 'Set on this cell', icon: 'editImage', order: 1 },
        current: { heading: 'Current default style', icon: 'formatImage', order: 2 },
        diagram: { heading: 'Diagram default (named style)', icon: 'thinNoteImage', order: 3 },
        theme: { heading: 'Theme default', icon: 'contrastImage', order: 4 },
        config: { heading: 'Configuration default', icon: 'gearImage', order: 5 },
        factory: { heading: 'Shape (factory) default', icon: 'thinShapesImage', order: 6 }
    };

    function settingsOf(key) {
        var s = tokenSettings[key] || {};
        return {
            copy: s.copy || 'present',
            paste: s.paste || 'copied',
            sources: Array.isArray(s.sources) && s.sources.length === DEFAULT_SOURCE_ORDER.length ? s.sources.slice() : DEFAULT_SOURCE_ORDER.slice()
        };
    }

    function saveSettings(key, settings) {
        tokenSettings[key] = settings;
        writeStored(PROPS_TOKENS_KEY, tokenSettings);
    }

    // Categories by style key, checked in order (the first match wins), each with its icon.
    var CATEGORY_RULES = [
        ['Image', 'imageImage', /^image|^imageAspect$/i],
        ['Label', 'textFormatImage', /^(noLabel|overflow|labelPadding|labelPosition|verticalLabelPosition|labelBackgroundColor|labelBorderColor|labelWidth|textDirection|textOpacity|horizontal|autosize|autosizeText|shapeInside.*|spacing.*|whiteSpace|html|placeholders|movableLabel|boundedLbl|fontColor|fontSize|fontFamily|fontStyle|align|verticalAlign)$/i],
        ['Connections', 'linkImage', /^(portConstraint|portConstraintRotation|connectable|allowArrows|snapToPoint|outlineConnect|perimeterSpacing|sourcePortConstraint|targetPortConstraint|jettySize|orthogonal|orthogonalLoop|edgeStyle|elbow|curved|bezier|bendable|segment|noJump|jumpLayers|jumpStyle|jumpSize|anchorPointDirection|ignoreEdge|flowAnimation.*|arrowSize|arrowWidth|startWidth|endWidth|start(Arrow|Fill|Size|FillColor|StrokeColor)|end(Arrow|Fill|Size|FillColor|StrokeColor)|sourcePerimeterSpacing|targetPerimeterSpacing|fixedPointSpacing)$/i],
        ['Container', 'addBoxImage', /^(container|containerType|dropTarget|collapsible|collapsedPoints|foldingIcon.*|recursiveResize|resizeParent.*|resizeLast.*|expand|expandToFront|contract|part|childLayout|stackLayout|horizontalStack|resizeChildren|moveCells|treeFolding|treeMoving|marginBottom|marginTop|marginLeft|marginRight|fixedRows|rowLines|columnLines|colspan|rowspan|tableRender|autosizeGrid|gridSpacing|gridPadding|gridColumns|gridCellWidth|gridCellHeight|gridFit)$/i],
        ['Behavior', 'selectImage', /^(editable|movable|resizable|resizeWidth|resizeHeight|rotatable|cloneable|deletable|locked|lockedGroup|lockedGroupIcon|pointerEvents|selectParentFirst|editIcon|moveIcon|connectIcon|metaEdit|backgroundOutline|enumerate|enumerateValue)$/i],
        ['Fill and Line', 'fillColorImage', /(Color|Opacity|^darkOpacity2$|^fillStyle$|^fillWeight$|^hachure.*|^jiggle$|^curveFitting$|^simplification$|^disableMultiStroke.*|^sketch.*|^comic$|^dashed$|^dash.*|^strokeWidth$|^linecap$|^linejoin$|^miterlimit$|^shadow|^glass$|^fixDash$|^fixedDash$)/i],
        ['Shape', 'shapesImage', /.*/]
    ];

    // An icon per token (draw.io's own where it has one; '#side-*' are drawn here). Tokens not listed get their category's icon.
    var TOKEN_ICONS = {
        arcSize: 'Format.roundedBendImage', absoluteArcSize: 'Format.sharpBendImage', rounded: 'Format.curvedBendImage',
        roundedPerimeter: 'Format.ovalMarkerImage', perimeter: 'zoomFitImage', size: 'fullscreenImage', fixedSize: 'thinRectangleImage',
        fixedWidth: 'alignHorizontalCenterImage', double: 'duplicateImage', margin: 'indentImage', footerSize: 'horizontalRuleImage',
        footerColor: 'Format.filledEdgeImage', startSize: 'alignTopImage', top: '#side-top', bottom: '#side-bottom', left: '#side-left',
        right: '#side-right', dx: '#side-left', dy: '#side-top', direction: '#compass', swimlaneHead: 'alignVerticalTopImage',
        swimlaneBody: 'alignVerticalBottomImage', separatorColor: 'Format.pipeEdgeImage', fixedHeader: 'alignBottomImage',
        base: 'Format.taperedArrowImage', position: 'Format.boxMarkerImage', position2: 'Format.diamondThinMarkerImage', tipX: 'arrowRightImage',
        tipY: 'arrowDownImage', width: 'alignHorizontalRightImage', zigzagOffset: 'Format.horizontalIsometricImage',
        centerRadius: 'Format.circleMarkerImage', centerColor: 'Format.ovalFilledMarkerImage', tabHeight: 'addRowAboveImage',
        tabWidth: 'addColumnLeftImage', tabPosition: 'alignHorizontalLeftImage', noLabel: 'hiddenImage', overflow: 'thinExpandImage',
        shapeInsideShape: 'thinShapesImage', shapeInsidePadding: 'outdentImage', autosize: 'autosizeImage', movableLabel: 'textFormatImage',
        horizontal: 'verticalTextImage', boundedLbl: 'Format.connectionImage', imageAspect: 'imageImage', imageAlign: 'alignLeftImage',
        imageVerticalAlign: 'alignMiddleImage', imageWidth: 'alignJustifyImage', imageHeight: 'alignCenterImage', fillOpacity: 'opacityImage',
        strokeOpacity: 'strokeColorImage', fixDash: 'Format.dashMarkerImage', dashGap: 'Format.halfCircleMarkerImage',
        dashOffset: 'Format.baseDashMarkerImage', dashPattern: 'Format.crossMarkerImage', linecap: 'Format.circlePlusMarkerImage',
        linejoin: 'Format.blockThinMarkerImage', miterlimit: 'Format.diamondMarkerImage', fillWeight: 'backgroundColorImage',
        hachureAngle: 'Format.verticalIsometricImage', hachureGap: 'Format.ERmanyMarkerImage', jiggle: 'freehandImage',
        curveFitting: 'Format.curvedImage', simplification: 'removeFormatImage', disableMultiStroke: 'strikethroughImage',
        disableMultiStrokeFill: 'underlineImage', sketchStyle: 'sparklesImage', darkOpacity: 'contrastImage', darkOpacity2: 'thinDarkImage',
        comic: 'thinGestureImage', portConstraint: 'Format.EROneMarkerImage', portConstraintRotation: 'syncImage', connectable: 'linkImage',
        allowArrows: 'Format.arrowImage', snapToPoint: 'Format.ERmandOneMarkerImage', outlineConnect: 'outlineImage',
        sourcePortConstraint: 'arrowUpImage', targetPortConstraint: 'Format.ERzeroToOneMarkerImage', bezier: 'Format.ERoneToManyMarkerImage',
        noJump: 'Format.straightImage', jumpLayers: 'layersImage', orthogonal: 'Format.orthogonalImage', bendable: 'Format.wireEdgeImage',
        segment: 'Format.horizontalElbowImage', anchorPointDirection: 'sendImage', ignoreEdge: 'Format.noMarkerImage',
        flowAnimationDirection: 'doubleArrowDownImage', flowAnimationDuration: 'calendarImage', flowAnimationTimingFunction: 'undoImage',
        arrowSize: 'Format.blockFilledMarkerImage', arrowWidth: 'Format.simpleArrowImage', startWidth: 'Format.classicThinMarkerImage',
        endWidth: 'Format.doubleBlockMarkerImage', startFill: 'Format.openFilledMarkerImage', endFill: 'Format.diamondFilledMarkerImage',
        startFillColor: 'Format.classicFilledMarkerImage', endFillColor: 'Format.blockThinFilledMarkerImage',
        startStrokeColor: 'Format.classicMarkerImage', endStrokeColor: 'Format.blockMarkerImage', perimeterSpacing: 'spacingImage',
        orthogonalLoop: 'Format.verticalElbowImage', jettySize: 'Format.linkEdgeImage', fixedPointSpacing: 'Format.asyncMarkerImage',
        container: 'addBoxImage', containerType: 'tableImage', dropTarget: 'toBackImage', collapsible: 'expandLessImage',
        foldingIconSize: 'minusImage', recursiveResize: 'fullscreenExitImage', expand: 'expandMoreImage', expandToFront: 'toFrontImage',
        contract: 'zoomOutImage', collapsedPoints: 'Format.ERzeroToManyMarkerImage', part: 'extensionImage', resizeLast: 'addColumnRightImage',
        resizeLastRow: 'addRowBelowImage', rowLines: 'Format.doubleBlockFilledMarkerImage', columnLines: 'removeColumnImage',
        fixedRows: 'removeRowImage', colspan: 'dockRightImage', rowspan: 'rightPanelOpenImage', tableRender: 'thinGridImage',
        autosizeGrid: 'zoomInImage', moveCells: 'moveImage', treeFolding: 'layoutImage', treeMoving: 'shareImage', editable: 'editImage',
        movable: 'thinOpenImage', resizable: 'compareImage', resizeWidth: 'Format.asyncFilledMarkerImage', resizeHeight: 'doubleArrowUpImage',
        rotatable: 'refreshImage', cloneable: 'copyImage', deletable: 'trashImage', lockedGroup: 'lockedImage', lockedGroupIcon: 'unlockedImage',
        pointerEvents: 'selectImage', selectParentFirst: 'groupImage', editIcon: 'thinFormatImage', moveIcon: 'thinSparklesImage',
        connectIcon: 'plusImage', metaEdit: 'tooltipImage', backgroundOutline: 'thinNoteImage', enumerate: 'orderedListImage',
        enumerateValue: 'tagsImage'
    };

    // icons draw.io does not have, drawn as data URIs in its line style
    var DRAWN = {
        'side-top': 'M4 4h16', 'side-bottom': 'M4 20h16', 'side-left': 'M4 4v16', 'side-right': 'M20 4v16'
    };

    function drawnIcon(name) {
        var svg;
        if (name === 'silo') // the Silo app icon (same drawing as Assets/Silo.svg, from Assets/Make-SiloIcon.ps1); white body, so not an adaptive (inverted) asset
            svg = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" stroke-linecap="round" stroke-linejoin="round"><path d="M11.5,3.8 A5,2 0 0 1 21.5,3.8 V15.2 A5,2 0 0 1 11.5,15.2 Z" fill="#fff"/><g fill="none" stroke="#000" stroke-width="2"><path d="M11.5,3.8 V15.2 A5,2 0 0 0 21.5,15.2 V3.8"/><path d="M11.5,3.8 A5,2 0 1 1 21.5,3.8 A5,2 0 1 1 11.5,3.8 Z"/></g><path d="M8.6,8.6 L14.49,12 L14.49,18.8 L8.6,22.2 L2.71,18.8 L2.71,12 Z" fill="#fff" stroke="#fff" stroke-width="4.2"/>' +
                '<g fill="none" stroke="#000" stroke-width="2"><path d="M8.6,8.6 L14.49,12 L14.49,18.8 L8.6,22.2 L2.71,18.8 L2.71,12 Z"/><path d="M2.71,12 L8.6,15.4 L14.49,12 M8.6,15.4 L8.6,22.2"/></g></svg>';
        else if (DRAWN[name])
            svg = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" stroke="#000"><path d="M4 4h16v16H4z" stroke-width="1.2" stroke-dasharray="2 2" opacity=".5"/><path d="' + DRAWN[name] + '" stroke-width="2.6" stroke-linecap="square"/></svg>';
        else if (name === 'compass')
            svg = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><circle cx="12" cy="12" r="9" fill="none" stroke="#000" stroke-width="1.6"/><path d="M12 5l3 7h-6z" fill="#000"/><path d="M12 19l-3-7h6z" fill="none" stroke="#000" stroke-width="1.2"/></svg>';
        return svg ? 'data:image/svg+xml;base64,' + btoa(svg) : null;
    }

    function iconSource(name) {
        if (!name) return null;
        if (name.charAt(0) === '#') return drawnIcon(name.substring(1));
        if (name.indexOf('Format.') === 0) {
            var f = window.Format && window.Format[name.substring(7)];
            return f ? (f.src || f) : null;
        }
        var e = window.Editor && window.Editor[name];
        return e ? (e.src || e) : null;
    }

    function categoryOf(key) {
        for (var i = 0; i < CATEGORY_RULES.length; i++)
            if (CATEGORY_RULES[i][2].test(key)) return CATEGORY_RULES[i];
        return CATEGORY_RULES[CATEGORY_RULES.length - 1];
    }

    function tokenIcon(key) {
        return TOKEN_ICONS[key] || categoryOf(key)[1];
    }

    /** The cell's own key=value pairs and the names of the named styles its style starts with. */
    function parseStyle(style) {
        var own = {}, named = [];
        (style || '').split(';').forEach(function (token) {
            if (!token) return;
            var eq = token.indexOf('=');
            if (eq < 0) named.push(token);
            else own[token.substring(0, eq)] = token.substring(eq + 1);
        });
        return { own: own, named: named };
    }

    /** The value a source gives a token for a cell (undefined: it gives none). */
    function sourceValue(graph, cell, key, prop, sstate, panel, source) {
        var model = graph.getModel();
        var edge = model.isEdge(cell);
        switch (source) {
            case 'binding': {
                var template = getAttribute(cell, 'silo-style.' + key);
                return template === null || template === undefined || template === '' ? undefined : template;
            }
            case 'local':
                return parseStyle(model.getStyle(cell)).own[key];
            case 'current': {
                var current = edge ? graph.currentEdgeStyle : graph.currentVertexStyle;
                return current ? current[key] : undefined;
            }
            case 'diagram': {
                var sheet = graph.getStylesheet();
                var named = parseStyle(model.getStyle(cell)).named;
                for (var i = named.length - 1; i >= 0; i--) {
                    var style = sheet.styles && sheet.styles[named[i]];
                    if (style && style[key] !== undefined) return style[key];
                }
                return undefined;
            }
            case 'theme': {
                var theme = edge ? graph.getStylesheet().getDefaultEdgeStyle() : graph.getStylesheet().getDefaultVertexStyle();
                return theme ? theme[key] : undefined;
            }
            case 'config': {
                var config = window.Graph && (edge ? window.Graph.prototype.defaultEdgeStyle : window.Graph.prototype.defaultVertexStyle);
                return config ? config[key] : undefined;
            }
            case 'factory':
                if (!prop) return undefined;
                return typeof prop.getDefaultValue === 'function'
                    ? guard('propertiesPanel.default', function () { return prop.getDefaultValue(sstate, panel); })
                    : prop.defVal;
        }
        return undefined;
    }

    /** Where the value in effect comes from: binding, local, diagram (named style), theme, or factory. */
    function scopeOf(graph, cell, key) {
        if (sourceValue(graph, cell, key, null, null, null, 'binding') !== undefined) return 'binding';
        if (sourceValue(graph, cell, key, null, null, null, 'local') !== undefined) return 'local';
        if (sourceValue(graph, cell, key, null, null, null, 'diagram') !== undefined) return 'diagram';
        if (sourceValue(graph, cell, key, null, null, null, 'theme') !== undefined) return 'theme';
        return 'factory';
    }

    /** The first default, in the token's source order, that has a value (the binding is not a default; undefined: none). */
    function firstDefault(graph, cell, key, prop, sstate, panel) {
        var order = settingsOf(key).sources;
        for (var i = 0; i < order.length; i++) {
            if (order[i] === 'binding') continue;
            var v = sourceValue(graph, cell, key, prop, sstate, panel, order[i]);
            if (v !== undefined && v !== null) return v;
        }
        return undefined;
    }

    function icon(name, title, size, opacity) {
        var img = document.createElement('img');
        var src = iconSource(name);
        if (src) img.src = src;
        if (name !== '#silo') img.className = 'geAdaptiveAsset';
        img.title = title || '';
        img.alt = title || '';
        img.style.cssText = 'width:' + (size || 16) + 'px;height:' + (size || 16) + 'px;vertical-align:middle;flex:0 0 auto;' +
            (opacity !== undefined ? 'opacity:' + opacity + ';' : '');
        return img;
    }

    function toolButton(name, title, on, click, size) {
        var b = document.createElement('button');
        b.type = 'button';
        b.title = title;
        b.setAttribute('aria-label', title);
        b.setAttribute('aria-pressed', on ? 'true' : 'false');
        var px = size || 24;
        b.style.cssText = 'width:' + (px + 2) + 'px;height:' + px + 'px;padding:0;margin-left:2px;border-radius:4px;cursor:pointer;display:inline-flex;' +
            'align-items:center;justify-content:center;flex:0 0 auto;border:1px solid ' + (on ? '#7a4fd6' : 'transparent') + ';background:' +
            (on ? 'rgba(122,79,214,0.18)' : 'transparent') + ';';
        b.appendChild(icon(name, title, px - 8));
        b.addEventListener('click', function (e) { e.preventDefault(); e.stopPropagation(); click(e); });
        return b;
    }

    /** The editor for one property: checkbox, list, number, color or text, by the property's type. */
    function valueEditor(prop, value, apply) {
        var input;
        var type = prop.type || 'string';
        if (type === 'bool') {
            input = document.createElement('input');
            input.type = 'checkbox';
            input.checked = value === true || value === '1' || value === 1 || value === 'true';
            input.addEventListener('change', function () { apply(input.checked ? '1' : '0'); });
        } else if (type === 'enum' && prop.enumList) {
            input = document.createElement('select');
            prop.enumList.forEach(function (item) {
                var option = document.createElement('option');
                option.value = item.val;
                option.textContent = item.dispName || item.val;
                if (String(item.val) === String(value)) option.selected = true;
                input.appendChild(option);
            });
            input.addEventListener('change', function () { apply(input.value); });
        } else if (type === 'int' || type === 'float') {
            input = document.createElement('input');
            input.type = 'number';
            if (prop.min !== undefined) input.min = prop.min;
            if (prop.max !== undefined) input.max = prop.max;
            input.step = type === 'int' ? '1' : 'any';
            input.value = value === undefined || value === null ? '' : value;
            input.addEventListener('change', function () { if (input.value !== '') apply(input.value); });
        } else if (type === 'color' && /^#[0-9a-f]{6}$/i.test(String(value || ''))) {
            input = document.createElement('input');
            input.type = 'color';
            input.value = value;
            input.addEventListener('change', function () { apply(input.value); });
        } else if (type === 'readOnly' || type === 'staticArr' || type === 'dynamicArr' || prop.dependentProps) {
            input = document.createElement('span');
            input.textContent = value === undefined || value === null ? '' : String(value);
            input.style.opacity = '0.7';
        } else {
            input = document.createElement('input');
            input.type = 'text';
            input.value = value === undefined || value === null ? '' : value;
            input.addEventListener('change', function () { apply(input.value); });
        }

        input.setAttribute('aria-label', prop.dispName || prop.name);
        // draw.io styles the Format panel's own inputs (positions, widths, alignment): ours undo that and fill their cell
        if (input.tagName !== 'SPAN' && input.type !== 'checkbox')
            input.style.cssText = 'position:static;float:none;display:block;margin:0;width:100%;max-width:100%;box-sizing:border-box;' +
                'text-align:left;font-size:11px;height:20px;padding:0 3px;';
        else if (input.type === 'checkbox')
            input.style.cssText = 'position:static;float:none;margin:0;';
        return input;
    }

    // ---- Silo Copy Style / Paste Style ------------------------------------------------------------------------------

    var styleClipboard = null; // { values: { key: value }, from: cell id }

    /** Copies the tokens of the first selected cell the way each token's Copy Style setting says. */
    function siloCopyStyle(graph, rows) {
        var cell = graph.getSelectionCell();
        if (!cell) return;

        var values = {};
        rows.forEach(function (row) {
            var mode = settingsOf(row.key).copy;
            if (mode === 'present') {
                var own = parseStyle(graph.getModel().getStyle(cell)).own[row.key];
                if (own !== undefined) values[row.key] = own;
            } else if (mode === 'effective' && row.value !== undefined && row.value !== null) {
                values[row.key] = String(row.value);
            }
        });

        styleClipboard = { values: values, from: cell.id };
        post('silo.log', { message: 'Silo Copy Style: ' + Object.keys(values).length + ' tokens' });
    }

    /** Pastes onto every selected cell the way each token's Paste Style setting says. */
    function siloPasteStyle(graph, rows, sstate, panel) {
        if (!styleClipboard) return;

        var cells = graph.getSelectionCells();
        var keys = {};
        rows.forEach(function (row) { keys[row.key] = row.prop; });
        for (var k in styleClipboard.values) if (!(k in keys)) keys[k] = null;

        graph.getModel().beginUpdate();
        try {
            cells.forEach(function (cell) {
                for (var key in keys) {
                    var mode = settingsOf(key).paste;
                    if (mode === 'none') continue;

                    if (Object.prototype.hasOwnProperty.call(styleClipboard.values, key))
                        graph.setCellStyles(key, styleClipboard.values[key], [cell]);
                    else if (mode === 'replace') {
                        var fallback = firstDefault(graph, cell, key, keys[key], sstate, panel);
                        graph.setCellStyles(key, fallback === undefined ? null : String(fallback), [cell]);
                    }
                }
            });
        } finally {
            graph.getModel().endUpdate();
        }
    }

    // ---- the Advanced Property Menu --------------------------------------------------------------------------------

    var openMenu = null;

    function closeMenu() {
        if (!openMenu) return;
        openMenu.remove();
        document.removeEventListener('mousedown', openMenu._outside, true);
        document.removeEventListener('keydown', openMenu._escape, true);
        openMenu = null;
    }

    function menuColors(anchor) {
        var dark = document.body.classList.contains('geDarkMode') || /\bgeDark/.test(document.documentElement.className) ||
            document.documentElement.getAttribute('data-bs-theme') === 'dark' ||
            (typeof Editor !== 'undefined' && typeof Editor.isDarkMode === 'function' && !!Editor.isDarkMode());
        // the nearest ancestor with an opaque background (the format panel itself is often transparent)
        var bg = null;
        for (var el = anchor; el && !bg; el = el.parentElement) {
            var c = getComputedStyle(el).backgroundColor;
            if (c && c !== 'transparent' && !/rgba\(.*,\s*0\)$/.test(c)) bg = c;
        }
        var fg = getComputedStyle(anchor).color || (dark ? '#e0e0e0' : '#000');
        if (!bg) bg = dark ? '#2a2a2a' : '#ffffff';
        return { bg: bg, fg: fg, dark: dark };
    }

    /** The token's menu: how Copy Style and Paste Style treat it, and its sources (each with its value here). */
    function showTokenMenu(anchor, ctx) {
        closeMenu();
        var colors = menuColors(anchor);
        var settings = settingsOf(ctx.key);
        var menu = document.createElement('div');
        menu.setAttribute('role', 'menu');
        menu.style.cssText = 'position:fixed;z-index:100000;min-width:270px;max-width:340px;padding:0 0 6px;border-radius:8px;overflow:hidden;' +
            'font:12px Helvetica,Arial,sans-serif;box-shadow:0 6px 24px rgba(0,0,0,0.25);border:1px solid rgba(128,128,128,0.45);' +
            'background:' + colors.bg + ';color:' + colors.fg + ';';

        var head = document.createElement('div');
        head.style.cssText = 'padding:8px 10px;font-weight:bold;font-size:13px;border-bottom:2px solid rgba(128,128,128,0.35);display:flex;align-items:center;gap:6px;';
        head.appendChild(icon(tokenIcon(ctx.key), '', 18));
        head.appendChild(document.createTextNode('Advanced Property Menu — ' + ctx.label));
        menu.appendChild(head);

        function section(title, iconName) {
            var s = document.createElement('div');
            s.style.cssText = 'padding:7px 10px 3px;font-weight:bold;font-style:italic;display:flex;align-items:center;gap:6px;' +
                'border-top:1px solid rgba(128,128,128,0.25);margin-top:2px;';
            s.appendChild(icon(iconName, '', 16));
            s.appendChild(document.createTextNode(title));
            menu.appendChild(s);
        }

        function item(parts, click, tip, extra) {
            var row = document.createElement('div');
            row.setAttribute('role', 'menuitem');
            row.tabIndex = -1;
            row.title = tip || '';
            row.style.cssText = 'display:flex;align-items:center;gap:7px;padding:4px 10px;cursor:pointer;' + (extra || '');
            row.addEventListener('mouseenter', function () { row.style.background = 'rgba(122,79,214,0.16)'; });
            row.addEventListener('mouseleave', function () { row.style.background = ''; });
            parts.forEach(function (p) { row.appendChild(typeof p === 'string' ? document.createTextNode(p) : p); });
            if (click) row.addEventListener('click', function (e) { e.stopPropagation(); click(e, row); });
            menu.appendChild(row);
            return row;
        }

        function check(on) {
            var c = icon('checkmarkImage', '', 14, on ? 1 : 0);
            return c;
        }

        // Copy Style
        section('Copy Style', 'copyImage');
        COPY_MODES.forEach(function (mode) {
            item([check(settings.copy === mode.id), icon(mode.icon, '', 16, mode.dim ? 0.4 : 1), mode.label], function () {
                settings.copy = mode.id;
                saveSettings(ctx.key, settings);
                closeMenu();
                ctx.refresh();
            }, mode.tip);
        });

        // Paste Style
        section('Paste Style', 'pasteImage');
        PASTE_MODES.forEach(function (mode) {
            item([check(settings.paste === mode.id), icon(mode.icon, '', 16), mode.label], function () {
                settings.paste = mode.id;
                saveSettings(ctx.key, settings);
                closeMenu();
                ctx.refresh();
            }, mode.tip);
        });

        // Sources: each with its value for this cell; the one in effect is checked; drag the handle to reorder
        section('Sources', 'layersImage');
        var sourcesBox = document.createElement('div');
        menu.appendChild(sourcesBox);

        function fillSources() {
            sourcesBox.innerHTML = '';
            settings.sources.forEach(function (source, index) {
                var def = SOURCE_LIST[source];
                var value = ctx.sourceValue(source);
                var inEffect = source === ctx.scope; // the source the value in effect comes from (a value set on the cell is none of these)

                var handle = icon('swapImage', 'Drag to reorder', 14, 0.75);
                handle.style.cursor = 'ns-resize';
                var valueText = document.createElement('span');
                valueText.style.cssText = 'margin-left:auto;opacity:0.7;font-family:monospace;font-size:11px;max-width:90px;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;';
                valueText.textContent = value === undefined || value === null ? '—' : String(value);
                var label = document.createElement('span');
                label.textContent = def.label;
                label.style.fontWeight = value !== undefined && value !== null ? 'bold' : 'normal';

                var parts = [check(inEffect), handle, icon(def.icon, '', 16), label, valueText];
                if (source === 'binding') parts.push(icon('arrowRightImage', '', 14));

                var row = item(parts, function (e, rowElement) {
                    if (source === 'binding') {
                        showBindingMenu(rowElement, ctx);
                        return;
                    }

                    if (value === undefined || value === null) return;
                    ctx.apply(String(value)); // the cell takes this source's value
                    closeMenu();
                }, source === 'binding' ? def.tip : def.tip + (value !== undefined && value !== null ? '. Click to set the cell to ' + value : ''));
                sourcesBox.appendChild(row);

                // reorder by dragging the handle (mouse capture on the document: the menu is a plain popup)
                handle.addEventListener('mousedown', function (e) {
                    e.preventDefault();
                    e.stopPropagation();
                    var from = index;
                    row.style.opacity = '0.6';

                    function move(ev) {
                        var rows = Array.prototype.slice.call(sourcesBox.children);
                        for (var i = 0; i < rows.length; i++) {
                            var box = rows[i].getBoundingClientRect();
                            if (ev.clientY >= box.top && ev.clientY <= box.bottom && i !== from) {
                                var moved = settings.sources.splice(from, 1)[0];
                                settings.sources.splice(i, 0, moved);
                                from = i;
                                saveSettings(ctx.key, settings);
                                fillSources();
                                sourcesBox.children[from].style.opacity = '0.6';
                                break;
                            }
                        }
                    }

                    function up() {
                        document.removeEventListener('mousemove', move, true);
                        document.removeEventListener('mouseup', up, true);
                        if (sourcesBox.children[from]) sourcesBox.children[from].style.opacity = '';
                    }

                    document.addEventListener('mousemove', move, true);
                    document.addEventListener('mouseup', up, true);
                });
            });
        }

        fillSources();

        // the token's own actions
        var footer = document.createElement('div');
        footer.style.cssText = 'border-top:1px solid rgba(128,128,128,0.25);margin-top:4px;padding-top:2px;';
        menu.appendChild(footer);
        var useDefault = item([icon('refreshImage', '', 16), 'Use Default'], function () {
            var v = ctx.firstDefault();
            ctx.apply(v === undefined ? null : String(v));
            closeMenu();
        }, 'Set the cell to the first default in the order of Sources above');
        footer.appendChild(useDefault);
        if (ctx.scope === 'local') {
            var clear = item([icon('crossImage', '', 16), 'Remove from Cell'], function () {
                ctx.apply(null);
                closeMenu();
            }, 'Take the value off the cell: what draw.io resolves next applies');
            footer.appendChild(clear);
        }

        document.body.appendChild(menu);
        var at = anchor.getBoundingClientRect();
        var w = menu.offsetWidth, h = menu.offsetHeight;
        var left = Math.max(4, Math.min(at.left - w - 6, window.innerWidth - w - 4));
        if (left < 4 || at.left - w - 6 < 4) left = Math.min(at.right + 6, window.innerWidth - w - 4);
        var top = Math.max(4, Math.min(at.top - 8, window.innerHeight - h - 4));
        menu.style.left = left + 'px';
        menu.style.top = top + 'px';

        menu._outside = function (e) { if (!menu.contains(e.target) && !(openBinding && openBinding.contains(e.target))) closeMenu(); };
        menu._escape = function (e) { if (e.key === 'Escape') closeMenu(); };
        document.addEventListener('mousedown', menu._outside, true);
        document.addEventListener('keydown', menu._escape, true);
        openMenu = menu;
    }

    var openBinding = null;

    /** Data Binding ▶: the cell's silo-style.<key> template, to edit or remove. */
    function showBindingMenu(row, ctx) {
        if (openBinding) openBinding.remove();
        var colors = menuColors(row);
        var sub = document.createElement('div');
        sub.setAttribute('role', 'menu');
        sub.style.cssText = 'position:fixed;z-index:100001;min-width:220px;padding:4px 0;border-radius:6px;font:12px Helvetica,Arial,sans-serif;' +
            'box-shadow:0 6px 20px rgba(0,0,0,0.25);border:1px solid rgba(128,128,128,0.45);background:' + colors.bg + ';color:' + colors.fg + ';';

        function subItem(iconName, text, click, enabled) {
            var r = document.createElement('div');
            r.setAttribute('role', 'menuitem');
            r.style.cssText = 'display:flex;align-items:center;gap:7px;padding:4px 10px;' + (enabled === false ? 'opacity:0.45;' : 'cursor:pointer;');
            r.appendChild(icon(iconName, '', 16));
            r.appendChild(document.createTextNode(text));
            if (enabled !== false) {
                r.addEventListener('mouseenter', function () { r.style.background = 'rgba(122,79,214,0.16)'; });
                r.addEventListener('mouseleave', function () { r.style.background = ''; });
                r.addEventListener('click', function (e) { e.stopPropagation(); click(); });
            }
            sub.appendChild(r);
        }

        var template = ctx.sourceValue('binding');
        var current = document.createElement('div');
        current.style.cssText = 'padding:4px 10px 6px;opacity:0.75;font-family:monospace;font-size:11px;word-break:break-all;';
        current.textContent = template ? 'silo-style.' + ctx.key + ' = ' + template : 'Not bound';
        sub.appendChild(current);
        subItem('editImage', template ? 'Edit Binding…' : 'Bind to Data…', function () { closeMenu(); ctx.editBinding(template || ''); });
        subItem('trashImage', 'Remove Binding', function () { closeMenu(); ctx.setBinding(null); }, !!template);

        document.body.appendChild(sub);
        var at = row.getBoundingClientRect();
        var left = at.right + 2;
        if (left + sub.offsetWidth > window.innerWidth - 4) left = Math.max(4, at.left - sub.offsetWidth - 2);
        sub.style.left = left + 'px';
        sub.style.top = Math.min(at.top, window.innerHeight - sub.offsetHeight - 4) + 'px';
        openBinding = sub;

        var dispose = function () { if (openBinding === sub) { sub.remove(); openBinding = null; } };
        // the submenu goes with the menu
        var watcher = setInterval(function () { if (!openMenu) { clearInterval(watcher); dispose(); } }, 150);
    }

    // ---- the panel ---------------------------------------------------------------------------------------------------

    function buildPropertiesPanel(panel, sstate) {
        var ui = panel.editorUi;
        var graph = ui.editor.graph;
        var cells = sstate.cells || [];
        var first = cells[0];
        var props = sstate.customProperties || {};
        var div = panel.createPanel();
        div.style.paddingTop = '6px';
        div.style.paddingBottom = '6px';

        function refresh() { ui.format.refresh(); }

        // the rows: draw.io's typed properties, plus (when showing everything) the cell's other own keys
        var rows = [];
        for (var key in props) {
            var prop = props[key];
            if (!prop || prop.type === 'separator' || prop.primary) continue;
            var visible = typeof prop.isVisible !== 'function' || guard('propertiesPanel.isVisible', function () { return prop.isVisible(sstate, panel); }) !== false;
            if (!visible && !propsView.all) continue;
            rows.push({ key: key, prop: prop, dim: !visible });
        }

        if (propsView.all && first) {
            var own = parseStyle(graph.getModel().getStyle(first)).own;
            for (var k in own)
                if (!props[k]) rows.push({ key: k, prop: { name: k, dispName: k, type: 'string' }, dim: false });
        }

        rows.forEach(function (row) {
            var p = row.prop;
            var current = sstate.style[row.key];
            if (current === undefined) current = sourceValue(graph, first, row.key, p, sstate, panel, 'factory');
            row.value = current;
            row.scope = scopeOf(graph, first, row.key);
            var category = categoryOf(row.key);
            row.group = propsView.group === 'source' ? row.scope : category[0];
            row.label = p.dispName || row.key;
            row.isLabel = category[0] === 'Label';
        });

        function apply(key, value) {
            graph.getModel().beginUpdate();
            try {
                graph.setCellStyles(key, value, graph.getSelectionCells());
            } finally {
                graph.getModel().endUpdate();
            }
        }

        // header: title, then the toolbar (one icon per action)
        var header = document.createElement('div');
        header.style.cssText = 'display:flex;align-items:center;flex-wrap:wrap;gap:2px 0;margin-bottom:4px;';
        var title = document.createElement('div');
        title.style.cssText = 'flex:1 1 auto;font-weight:bold;font-size:13px;cursor:pointer;user-select:none;display:flex;align-items:center;gap:4px;';
        title.setAttribute('role', 'button');
        title.setAttribute('aria-expanded', propsView.open ? 'true' : 'false');
        title.appendChild(icon(propsView.open ? 'expandMoreImage' : 'expandLessImage', '', 14));
        title.appendChild(icon('#silo', '', 16));
        title.appendChild(document.createTextNode('Properties'));
        title.addEventListener('click', function () { propsView.open = !propsView.open; saveView(); refresh(); });
        header.appendChild(title);
        if (propsView.open) {
            var tools = document.createElement('div');
            tools.style.cssText = 'display:flex;align-items:center;flex-wrap:wrap;';
            tools.appendChild(toolButton(propsView.all ? 'visibleImage' : 'hiddenImage',
                propsView.all ? 'Showing every token, also ones that do not apply now (click to hide those)' : 'Show every token, also ones that do not apply now',
                propsView.all, function () { propsView.all = !propsView.all; saveView(); refresh(); }));
            tools.appendChild(toolButton('unorderedListImage', 'Group by category', propsView.group === 'category',
                function () { propsView.group = 'category'; saveView(); refresh(); }));
            tools.appendChild(toolButton('layoutImage', 'Group by definition scope (where each value comes from)', propsView.group === 'source',
                function () { propsView.group = 'source'; saveView(); refresh(); }));
            tools.appendChild(toolButton('layersImage', 'Show the per-token layering buttons (Copy Style / Paste Style settings and sources)', propsView.layering,
                function () { propsView.layering = !propsView.layering; saveView(); refresh(); }));
            tools.appendChild(toolButton('thinShapesImage', 'Show what each token applies to (the shape or its label)', propsView.target,
                function () { propsView.target = !propsView.target; saveView(); refresh(); }));
            tools.appendChild(toolButton('codeImage', 'Show the style token names', propsView.names,
                function () { propsView.names = !propsView.names; saveView(); refresh(); }));
            tools.appendChild(toolButton('copyImage', 'Silo Copy Style: copy the tokens as each one\'s Copy Style setting says', false,
                function () { siloCopyStyle(graph, rows); refresh(); }));
            tools.appendChild(toolButton('pasteImage', styleClipboard ? 'Silo Paste Style: paste ' + Object.keys(styleClipboard.values).length + ' copied tokens as each one\'s Paste Style setting says' : 'Silo Paste Style (copy a style first)',
                false, function () { siloPasteStyle(graph, rows, sstate, panel); }));
            header.appendChild(tools);
        }
        div.appendChild(header);
        if (!propsView.open || !first) return div;

        // search
        var searchRow = document.createElement('div');
        searchRow.style.cssText = 'display:flex;align-items:center;gap:4px;margin:2px 0 6px;';
        searchRow.appendChild(icon('magnifyImage', 'Search', 16));
        var search = document.createElement('input');
        search.type = 'search';
        search.placeholder = 'Search properties';
        search.setAttribute('aria-label', 'Search properties');
        search.value = propsView.filter;
        search.style.cssText = 'position:static;flex:1;min-width:0;box-sizing:border-box;margin:0;font-size:11px;text-align:left;height:22px;padding:0 4px;';
        searchRow.appendChild(search);
        div.appendChild(searchRow);

        var groups = {}, order = [];
        rows.forEach(function (row) {
            if (!groups[row.group]) { groups[row.group] = []; order.push(row.group); }
            groups[row.group].push(row);
        });

        if (propsView.group === 'source')
            order.sort(function (a, b) { return SCOPES[a].order - SCOPES[b].order; });
        else
            order.sort(function (a, b) {
                return CATEGORY_RULES.findIndex(function (r) { return r[0] === a; }) - CATEGORY_RULES.findIndex(function (r) { return r[0] === b; });
            });

        var rowHeight = propsView.names ? 32 : 24;
        var list = document.createElement('div');
        order.forEach(function (name) {
            var groupIcon = propsView.group === 'source' ? SCOPES[name].icon : CATEGORY_RULES.find(function (r) { return r[0] === name; })[1];
            var groupTitle = propsView.group === 'source' ? SCOPES[name].heading : name;
            var collapsed = !!propsView.collapsed[propsView.group + ':' + name];

            var section = document.createElement('div');
            section.className = 'silo-prop-section';
            section.style.cssText = 'margin-top:8px;';

            // the heading: a band with the group's icon, its name and how many tokens it has; a click folds it
            var heading = document.createElement('div');
            heading.setAttribute('role', 'button');
            heading.setAttribute('aria-expanded', collapsed ? 'false' : 'true');
            heading.style.cssText = 'display:flex;align-items:center;gap:6px;padding:4px 6px;margin:0 -4px 3px;border-radius:4px;cursor:pointer;' +
                'font-weight:bold;font-size:12px;background:rgba(122,79,214,0.13);border-left:3px solid #7a4fd6;user-select:none;';
            heading.appendChild(icon(collapsed ? 'expandLessImage' : 'expandMoreImage', '', 12));
            heading.appendChild(icon(groupIcon, '', 16));
            heading.appendChild(document.createTextNode(groupTitle));
            var count = document.createElement('span');
            count.textContent = String(groups[name].length);
            count.style.cssText = 'margin-left:auto;font-weight:normal;font-size:10px;opacity:0.7;';
            heading.appendChild(count);
            heading.addEventListener('click', function () {
                propsView.collapsed[propsView.group + ':' + name] = !collapsed;
                saveView();
                refresh();
            });
            section.appendChild(heading);
            if (collapsed) {
                list.appendChild(section);
                return;
            }

            groups[name].forEach(function (row) {
                var settings = settingsOf(row.key);
                var line = document.createElement('div');
                line.className = 'silo-prop-row';
                line.setAttribute('data-search', (row.label + ' ' + row.key + ' ' + groupTitle).toLowerCase());
                line.style.cssText = 'display:flex;align-items:center;gap:4px;min-height:' + rowHeight + 'px;margin:' + (propsView.names ? 3 : 1) + 'px 0;' +
                    (row.dim ? 'opacity:0.55;' : '');

                var ctx = {
                    key: row.key, label: row.label, scope: row.scope, refresh: refresh,
                    apply: function (v) { apply(row.key, v); },
                    sourceValue: function (s) { return sourceValue(graph, first, row.key, row.prop, sstate, panel, s); },
                    firstDefault: function () { return firstDefault(graph, first, row.key, row.prop, sstate, panel); },
                    setBinding: function (template) {
                        graph.getModel().beginUpdate();
                        try {
                            graph.getSelectionCells().forEach(function (c) { graph.setAttributeForCell(c, 'silo-style.' + row.key, template); });
                        } finally {
                            graph.getModel().endUpdate();
                        }
                    },
                    editBinding: function (template) {
                        var set = this.setBinding;
                        var done = function (value) { if (value !== null && value !== undefined) set(value === '' ? null : value); };
                        if (window.FilenameDialog) {
                            var dlg = new window.FilenameDialog(ui, template, 'Bind', done, 'Template for ' + row.key + ' (e.g. {push:cpu})');
                            ui.showDialog(dlg.container, 360, 90, true, true);
                            if (dlg.init) dlg.init();
                        } else done(prompt('Template for ' + row.key + ' (e.g. {push:cpu})', template));
                    }
                };

                // the layering button: how Copy/Paste Style treat the token; opens its Advanced Property Menu
                if (propsView.layering) {
                    var copyMode = COPY_MODES.find(function (m) { return m.id === settings.copy; });
                    var pasteMode = PASTE_MODES.find(function (m) { return m.id === settings.paste; });
                    var layer = toolButton(copyMode.icon, 'Copy: ' + copyMode.label + ' · Paste: ' + pasteMode.label + ' · value from: ' +
                        SCOPES[row.scope].heading.toLowerCase() + '. Click for the Advanced Property Menu', false,
                        function (e) { showTokenMenu(e.currentTarget, ctx); }, 22);
                    layer.firstChild.style.opacity = copyMode.dim ? '0.4' : '1';
                    layer.style.margin = '0';
                    line.appendChild(layer);
                }

                line.appendChild(icon(tokenIcon(row.key), '', 16));

                var label = document.createElement('div');
                label.style.cssText = 'flex:1 1 auto;min-width:0;overflow:hidden;line-height:1.2;white-space:normal;overflow-wrap:break-word;';
                label.title = row.label + '  (' + row.key + ', ' + SCOPES[row.scope].heading.toLowerCase() + ')' + (row.dim ? ' -- does not apply now' : '');
                label.appendChild(document.createTextNode(row.label));
                if (propsView.names) {
                    // the token on a line of its own under the name, so neither is cut short
                    var code = document.createElement('code');
                    code.textContent = row.key;
                    code.style.cssText = 'display:block;font-size:10px;opacity:0.75;white-space:normal;word-break:break-all;margin-top:1px;';
                    label.appendChild(code);
                }
                line.appendChild(label);

                if (propsView.target)
                    line.appendChild(icon(row.isLabel ? 'textFormatImage' : 'thinRectangleImage', row.isLabel ? 'Applies to the label' : 'Applies to the shape', 14, 0.8));

                var holder = document.createElement('div');
                // a checkbox needs only its own width; other editors get a fixed share of the row
                holder.style.cssText = (row.prop.type === 'bool' ? 'flex:0 0 auto;padding:0 4px;' : 'flex:0 0 34%;') + 'min-width:0;overflow:hidden;';
                holder.appendChild(valueEditor(row.prop, row.value, function (v) { apply(row.key, v); }));
                line.appendChild(holder);

                var reset = toolButton('crossImage', 'Remove this value from the cell', false, function () { apply(row.key, null); }, 18);
                reset.style.visibility = row.scope === 'local' ? 'visible' : 'hidden';
                reset.style.margin = '0';
                line.appendChild(reset);

                section.appendChild(line);
            });

            list.appendChild(section);
        });

        if (rows.length === 0) {
            var none = document.createElement('div');
            none.textContent = 'No typed properties for this selection.';
            none.style.opacity = '0.7';
            list.appendChild(none);
        }

        div.appendChild(list);

        function filter() {
            propsView.filter = search.value;
            var q = search.value.trim().toLowerCase();
            Array.prototype.forEach.call(list.querySelectorAll('.silo-prop-section'), function (section) {
                var shown = 0, all = section.querySelectorAll('.silo-prop-row');
                Array.prototype.forEach.call(all, function (r) {
                    var match = !q || r.getAttribute('data-search').indexOf(q) >= 0;
                    r.style.display = match ? 'flex' : 'none';
                    if (match) shown++;
                });
                section.style.display = shown > 0 || all.length === 0 && !q ? '' : 'none';
            });
        }

        search.addEventListener('input', filter);
        filter();
        return div;
    }

    // ---- the default diagram style (the Style tab with nothing selected) ------------------------------------------------
    //
    // Replaces draw.io's built-in style presets with the same kind of property grid, editing the diagram's default vertex or
    // edge style: it starts from draw.io's own default (captured the first time the tab shows) and each change goes to
    // graph.currentVertexStyle / currentEdgeStyle (what new shapes get) and to the stylesheet's default style (what shapes
    // without their own value look like). A reset puts back the captured default.
    // draw.io internals used (VERIFY on a version change): DiagramStylePanel.prototype.init, graph.currentVertexStyle /
    // currentEdgeStyle, graph.getStylesheet().get/putDefaultVertexStyle / get/putDefaultEdgeStyle, Editor.commonVertexProperties /
    // commonEdgeProperties.

    var DEFAULT_STYLE_KEY = 'silo.defaultStylePanel.target';
    var STYLE_ENUMS = {
        align: ['left', 'center', 'right'], verticalAlign: ['top', 'middle', 'bottom'], whiteSpace: ['wrap', 'nowrap'],
        edgeStyle: ['none', 'orthogonalEdgeStyle', 'elbowEdgeStyle', 'entityRelationEdgeStyle', 'isometricEdgeStyle'],
        endArrow: ['none', 'classic', 'classicThin', 'block', 'blockThin', 'open', 'openThin', 'oval', 'diamond', 'diamondThin', 'box', 'halfCircle', 'dash', 'cross', 'circlePlus', 'ERone', 'ERmany'],
        startArrow: ['none', 'classic', 'classicThin', 'block', 'blockThin', 'open', 'openThin', 'oval', 'diamond', 'diamondThin', 'box', 'halfCircle', 'dash', 'cross', 'circlePlus', 'ERone', 'ERmany']
    };

    function basicProperty(name, label, type) {
        var prop = { name: name, dispName: label, type: type };
        if (STYLE_ENUMS[name]) {
            prop.type = 'enum';
            prop.enumList = STYLE_ENUMS[name].map(function (v) { return { val: v, dispName: v }; });
        }
        return prop;
    }

    var BASIC_VERTEX = [
        ['fillColor', 'Fill Color', 'color'], ['gradientColor', 'Gradient Color', 'color'], ['strokeColor', 'Line Color', 'color'],
        ['strokeWidth', 'Line Width', 'float'], ['dashed', 'Dashed', 'bool'], ['opacity', 'Opacity', 'int'], ['rounded', 'Rounded', 'bool'],
        ['shadow', 'Shadow', 'bool'], ['glass', 'Glass', 'bool'], ['sketch', 'Sketch', 'bool'], ['fontColor', 'Font Color', 'color'],
        ['fontSize', 'Font Size', 'int'], ['fontFamily', 'Font', 'string'], ['align', 'Horizontal Align', 'enum'],
        ['verticalAlign', 'Vertical Align', 'enum'], ['whiteSpace', 'Word Wrap', 'enum'], ['html', 'HTML Label', 'bool']
    ];
    var BASIC_EDGE = [
        ['strokeColor', 'Line Color', 'color'], ['strokeWidth', 'Line Width', 'float'], ['dashed', 'Dashed', 'bool'],
        ['edgeStyle', 'Connection', 'enum'], ['rounded', 'Rounded', 'bool'], ['curved', 'Curved', 'bool'], ['shadow', 'Shadow', 'bool'],
        ['sketch', 'Sketch', 'bool'], ['startArrow', 'Start Arrow', 'enum'], ['endArrow', 'End Arrow', 'enum'],
        ['startFill', 'Start Fill', 'bool'], ['endFill', 'End Fill', 'bool'], ['fontColor', 'Font Color', 'color'],
        ['fontSize', 'Font Size', 'int'], ['fontFamily', 'Font', 'string'], ['html', 'HTML Label', 'bool']
    ];

    function styleSnapshot(graph) {
        if (!graph.__siloStock) {
            var sheet = graph.getStylesheet();
            graph.__siloStock = {
                vertex: { current: window.mxUtils.clone(graph.currentVertexStyle || {}), sheet: window.mxUtils.clone(sheet.getDefaultVertexStyle() || {}) },
                edge: { current: window.mxUtils.clone(graph.currentEdgeStyle || {}), sheet: window.mxUtils.clone(sheet.getDefaultEdgeStyle() || {}) }
            };
        }
        return graph.__siloStock;
    }

    function writeDefaultStyle(graph, edge, current, sheetStyle) {
        var sheet = graph.getStylesheet();
        if (edge) { graph.currentEdgeStyle = current; sheet.putDefaultEdgeStyle(sheetStyle); }
        else { graph.currentVertexStyle = current; sheet.putDefaultVertexStyle(sheetStyle); }
        graph.refresh();
    }

    function buildDefaultStylePanel(panel) {
        var ui = panel.editorUi;
        var graph = ui.editor.graph;
        var edge = readStored(DEFAULT_STYLE_KEY, 'vertex') === 'edge';
        var stock = styleSnapshot(graph)[edge ? 'edge' : 'vertex'];
        var current = (edge ? graph.currentEdgeStyle : graph.currentVertexStyle) || {};
        var sheetStyle = (edge ? graph.getStylesheet().getDefaultEdgeStyle() : graph.getStylesheet().getDefaultVertexStyle()) || {};
        var div = panel.createPanel();
        div.style.paddingTop = '6px';
        div.style.paddingBottom = '6px';

        function refresh() { ui.format.refresh(); }

        function effective(key) {
            return current[key] !== undefined ? current[key] : sheetStyle[key];
        }

        // the rows: the basics first, then draw.io's other typed properties for the kind of cell
        var rows = [], seen = {};
        (edge ? BASIC_EDGE : BASIC_VERTEX).forEach(function (b) {
            seen[b[0]] = true;
            rows.push({ key: b[0], prop: basicProperty(b[0], b[1], b[2]) });
        });

        var merged = {};
        for (var m in sheetStyle) merged[m] = sheetStyle[m];
        for (var n in current) merged[n] = current[n];
        var fake = { style: merged, cells: [], vertices: edge ? [] : [{}], edges: edge ? [{}] : [], customProperties: {} };
        ((edge ? window.Editor.commonEdgeProperties : window.Editor.commonVertexProperties) || []).forEach(function (p) {
            if (!p || p.type === 'separator' || !p.name || seen[p.name]) return;
            if (typeof p.isVisible === 'function' && guard('defaultStyle.isVisible', function () { return p.isVisible(fake, panel); }) === false) return;
            seen[p.name] = true;
            rows.push({ key: p.name, prop: p });
        });

        rows.forEach(function (row) {
            var value = effective(row.key);
            if (value === undefined)
                value = typeof row.prop.getDefaultValue === 'function'
                    ? guard('defaultStyle.default', function () { return row.prop.getDefaultValue(fake, panel); }) : row.prop.defVal;
            row.value = value;
            row.changed = String(effective(row.key)) !== String(stock.current[row.key] !== undefined ? stock.current[row.key] : stock.sheet[row.key]);
        });

        function change(key, value) {
            var nextCurrent = window.mxUtils.clone(current), nextSheet = window.mxUtils.clone(sheetStyle);
            [nextCurrent, nextSheet].forEach(function (style) {
                if (value === null || value === undefined || value === '') delete style[key];
                else style[key] = value;
            });
            writeDefaultStyle(graph, edge, nextCurrent, nextSheet);
            refresh();
        }

        function restore(key) {
            var nextCurrent = window.mxUtils.clone(current), nextSheet = window.mxUtils.clone(sheetStyle);
            if (stock.current[key] !== undefined) nextCurrent[key] = stock.current[key]; else delete nextCurrent[key];
            if (stock.sheet[key] !== undefined) nextSheet[key] = stock.sheet[key]; else delete nextSheet[key];
            writeDefaultStyle(graph, edge, nextCurrent, nextSheet);
            refresh();
        }

        // header: the title and the toolbar
        var header = document.createElement('div');
        header.style.cssText = 'display:flex;align-items:center;flex-wrap:wrap;gap:2px 0;margin-bottom:4px;';
        var title = document.createElement('div');
        title.style.cssText = 'flex:1 1 auto;font-weight:bold;font-size:13px;display:flex;align-items:center;gap:4px;';
        title.appendChild(icon('#silo', '', 16));
        title.appendChild(document.createTextNode('Default Style'));
        header.appendChild(title);
        var tools = document.createElement('div');
        tools.style.cssText = 'display:flex;align-items:center;';
        tools.appendChild(toolButton('thinRectangleImage', 'Default style of shapes', !edge, function () { writeStored(DEFAULT_STYLE_KEY, 'vertex'); refresh(); }));
        tools.appendChild(toolButton('Format.straightImage', 'Default style of connectors', edge, function () { writeStored(DEFAULT_STYLE_KEY, 'edge'); refresh(); }));
        tools.appendChild(toolButton('refreshImage', 'Reset the ' + (edge ? 'connector' : 'shape') + ' default style to draw.io\'s default', false, function () {
            writeDefaultStyle(graph, edge, window.mxUtils.clone(stock.current), window.mxUtils.clone(stock.sheet));
            refresh();
        }));
        header.appendChild(tools);
        div.appendChild(header);

        var hint = document.createElement('div');
        hint.textContent = 'What new ' + (edge ? 'connectors' : 'shapes') + ' look like, and what ones without their own value fall back to.';
        hint.style.cssText = 'font-size:10px;opacity:0.7;margin:0 0 6px;';
        div.appendChild(hint);

        var searchRow = document.createElement('div');
        searchRow.style.cssText = 'display:flex;align-items:center;gap:4px;margin:2px 0 6px;';
        searchRow.appendChild(icon('magnifyImage', 'Search', 16));
        var search = document.createElement('input');
        search.type = 'search';
        search.placeholder = 'Search properties';
        search.setAttribute('aria-label', 'Search properties');
        search.style.cssText = 'position:static;flex:1;min-width:0;box-sizing:border-box;margin:0;font-size:11px;text-align:left;height:22px;padding:0 4px;';
        searchRow.appendChild(search);
        div.appendChild(searchRow);

        var groups = {}, order = [];
        rows.forEach(function (row) {
            var category = categoryOf(row.key);
            row.category = category;
            if (!groups[category[0]]) { groups[category[0]] = []; order.push(category[0]); }
            groups[category[0]].push(row);
        });
        order.sort(function (a, b) {
            return CATEGORY_RULES.findIndex(function (r) { return r[0] === a; }) - CATEGORY_RULES.findIndex(function (r) { return r[0] === b; });
        });

        var list = document.createElement('div');
        order.forEach(function (name) {
            var section = document.createElement('div');
            section.className = 'silo-prop-section';
            section.style.cssText = 'margin-top:8px;';
            var heading = document.createElement('div');
            heading.style.cssText = 'display:flex;align-items:center;gap:6px;padding:4px 6px;margin:0 -4px 3px;border-radius:4px;' +
                'font-weight:bold;font-size:12px;background:rgba(122,79,214,0.13);border-left:3px solid #7a4fd6;';
            heading.appendChild(icon(groups[name][0].category[1], '', 16));
            heading.appendChild(document.createTextNode(name));
            section.appendChild(heading);

            groups[name].forEach(function (row) {
                var line = document.createElement('div');
                line.className = 'silo-prop-row';
                line.setAttribute('data-search', ((row.prop.dispName || row.key) + ' ' + row.key + ' ' + name).toLowerCase());
                line.style.cssText = 'display:flex;align-items:center;gap:4px;min-height:24px;margin:1px 0;';
                line.appendChild(icon(tokenIcon(row.key), '', 16));

                var label = document.createElement('div');
                label.style.cssText = 'flex:1 1 auto;min-width:0;overflow:hidden;line-height:1.2;white-space:normal;overflow-wrap:break-word;';
                label.title = (row.prop.dispName || row.key) + '  (' + row.key + ')';
                label.appendChild(document.createTextNode(row.prop.dispName || row.key));
                line.appendChild(label);

                var holder = document.createElement('div');
                holder.style.cssText = (row.prop.type === 'bool' ? 'flex:0 0 auto;padding:0 4px;' : 'flex:0 0 34%;') + 'min-width:0;overflow:hidden;';
                holder.appendChild(valueEditor(row.prop, row.value, function (v) { change(row.key, v); }));
                line.appendChild(holder);

                var reset = toolButton('crossImage', 'Back to draw.io\'s default for this property', false, function () { restore(row.key); }, 18);
                reset.style.visibility = row.changed ? 'visible' : 'hidden';
                reset.style.margin = '0';
                line.appendChild(reset);
                section.appendChild(line);
            });
            list.appendChild(section);
        });
        div.appendChild(list);

        search.addEventListener('input', function () {
            var q = search.value.trim().toLowerCase();
            Array.prototype.forEach.call(list.querySelectorAll('.silo-prop-section'), function (section) {
                var shown = 0;
                Array.prototype.forEach.call(section.querySelectorAll('.silo-prop-row'), function (r) {
                    var match = !q || r.getAttribute('data-search').indexOf(q) >= 0;
                    r.style.display = match ? 'flex' : 'none';
                    if (match) shown++;
                });
                section.style.display = shown > 0 ? '' : 'none';
            });
        });
        return div;
    }

    function installPropertiesPanel(ui) {
        if (options.propertiesPanel === false) return;

        var StyleFormatPanel = window.StyleFormatPanel;
        if (!StyleFormatPanel || !StyleFormatPanel.prototype.init) throw new Error('StyleFormatPanel.prototype.init not found');

        var init = StyleFormatPanel.prototype.init;
        StyleFormatPanel.prototype.init = function () {
            init.apply(this, arguments);

            var panel = this;
            guard('propertiesPanel', function () {
                closeMenu();

                // draw.io's own Property grid goes: Silo's Properties replaces it
                var grid = panel.container.querySelector('table.geProperties');
                var gridPanel = grid;
                while (gridPanel && gridPanel.parentNode !== panel.container) gridPanel = gridPanel.parentNode;
                if (gridPanel) panel.container.removeChild(gridPanel);

                var sstate = panel.editorUi.getSelectionState();
                if (!sstate || !sstate.cells || sstate.cells.length === 0) return;
                var built = buildPropertiesPanel(panel, sstate);
                built.classList.add('silo-props-root'); // the style panels leave it in place
                panel.container.appendChild(built);
            });
        };

        // the Style tab with nothing selected: the default diagram style instead of draw.io's style presets
        var DiagramStylePanel = window.DiagramStylePanel;
        if (DiagramStylePanel && DiagramStylePanel.prototype.init) {
            var styleInit = DiagramStylePanel.prototype.init;
            DiagramStylePanel.prototype.init = function () {
                var panel = this;
                var built = guard('defaultStyle', function () {
                    panel.container.appendChild(buildDefaultStylePanel(panel));
                    return true;
                });
                if (!built) styleInit.apply(this, arguments);
            };
        }
    }

    // ---- the style editor (Edit Style, Ctrl+E) ---------------------------------------------------------------------
    //
    // Replaces draw.io's Edit Style dialog (a plain textarea) with an editor for the style string: one token per line,
    // highlighted and checked as you type, with completion of keys and of the values a key takes (Ctrl+Space), Enter / ';'
    // that indent and end tokens, Shift+Alt+F to format, and a live preview. The preview runs the edited style through a
    // scratch copy of the cell (with its parent and children) in a second Graph, so the stack / tree layouts, the label
    // layout and autosize are draw.io's own, and draws over it what the tokens did: perimeter spacing, the label box and the
    // spacing around it, the text, title bands, stack margins and gaps, what resizeParent / resizeLast changed (dashed: the
    // cells as they are now), relative positions. A box model (as in a browser's dev tools) gives the numbers, and a list of
    // effects says what is not visible: tokens that do nothing here, behavior they switch, what Apply will move.
    // draw.io internals used (VERIFY on a version change): ui.actions.get('editStyle').funct, graph.getEditableCells,
    // graph.beginArrange / endArrange, ui.showDialog(elt, w, h, modal, closable, onClose, noScroll, transparent, minSize),
    // new Graph(container, model, renderHint, stylesheet), graph.layoutManager.executeLayoutForCells,
    // graph.getActualStartSize / getActualFooterSize, state.text (bounds, boundingBox, spacingTop / Right / Bottom / Left),
    // graph.getPreferredSizeForCell, Editor.commonVertexProperties / commonEdgeProperties, mxCellRenderer.defaultShapes,
    // mxStencilRegistry.stencils, mxStyleRegistry.values, mxMarker.markers.

    var SE_LAYOUTS = ['stackLayout', 'treeLayout', 'flowLayout', 'circleLayout', 'organicLayout', 'tableLayout', 'siloGrid'];
    var SE_FONTS = ['Helvetica', 'Arial', 'Verdana', 'Tahoma', 'Times New Roman', 'Georgia', 'Garamond', 'Courier New', 'Lucida Console', 'Comic Sans MS'];
    var SE_STACK_KEYS = ['horizontalStack', 'resizeLast', 'resizeParentMax', 'stackSpacing', 'stackBorder', 'marginTop', 'marginRight', 'marginBottom', 'marginLeft', 'allowGaps', 'stackUnitSize'];
    var SE_SPACING_KEYS = ['spacing', 'spacingTop', 'spacingRight', 'spacingBottom', 'spacingLeft'];
    var SE_INDENT = '    ';

    // type, default, what it does, (values)
    var STYLE_DOCS = {
        spacing: ['num', '2', 'Space between the shape\'s edge and its label box, on every side; spacingTop / Right / Bottom / Left add to it. Whole numbers only.'],
        spacingTop: ['num', '0', 'Extra space above the label, added to spacing.'],
        spacingRight: ['num', '0', 'Extra space right of the label, added to spacing.'],
        spacingBottom: ['num', '0', 'Extra space below the label, added to spacing.'],
        spacingLeft: ['num', '0', 'Extra space left of the label, added to spacing.'],
        perimeterSpacing: ['num', '0', 'Gap between the outline and the ends of the connectors attached to it.'],
        sourcePerimeterSpacing: ['num', '0', 'Connectors: extra gap between the start and the source\'s outline.'],
        targetPerimeterSpacing: ['num', '0', 'Connectors: extra gap between the end and the target\'s outline.'],
        labelPosition: ['enum', 'center', 'Where the label box is: on the shape (center) or beside it.', ['left', 'center', 'right']],
        verticalLabelPosition: ['enum', 'middle', 'Where the label box is: on the shape (middle), above or below it.', ['top', 'middle', 'bottom']],
        align: ['enum', 'center', 'Horizontal alignment of the text in the label box.', ['left', 'center', 'right']],
        verticalAlign: ['enum', 'middle', 'Vertical alignment of the text in the label box.', ['top', 'middle', 'bottom']],
        labelWidth: ['num', '', 'A fixed width for the label box, in place of the shape\'s width.'],
        labelPadding: ['padding', '0', 'Space between the text and its background / border (labelBackgroundColor, labelBorderColor); 1 to 4 numbers, like CSS padding. With overflow=fill, width or block it insets the text instead.'],
        labelBackgroundColor: ['color', 'none', 'Background of the text.'],
        labelBorderColor: ['color', 'none', 'Border around the text.'],
        html: ['bool', '0', 'The label is HTML: needed for word wrap, overflow and formatted text.'],
        whiteSpace: ['enum', '', 'wrap: an HTML label wraps at the label box\'s width.', ['wrap', 'nowrap']],
        overflow: ['enum', 'visible', 'How an HTML label uses its box: visible (may spill out), hidden (clipped), fill (fills it), width (fills its width), block, scroll.', ['visible', 'hidden', 'fill', 'width', 'block', 'scroll']],
        blockSpacing: ['bool', '0', 'With overflow=block: 1 keeps the spacing (it is ignored otherwise).'],
        noLabel: ['bool', '0', 'Hides the label.'],
        textDirection: ['enum', '', 'Direction of the text.', ['auto', 'ltr', 'rtl', 'vertical-lr', 'vertical-rl']],
        fontSize: ['num', '', 'Font size.'],
        fontFamily: ['font', '', 'Font.'],
        fontColor: ['color', '', 'Text color.'],
        fontStyle: ['num', '0', 'Flags, added up: 1 bold, 2 italic, 4 underline, 8 strikethrough.', ['0', '1', '2', '3', '4', '5', '6', '7', '8']],
        textOpacity: ['num', '100', 'Text opacity, 0 to 100.'],
        autosize: ['bool', '0', 'The shape resizes to fit its label: when the label is edited, when it is inserted, and with Arrange > Autosize.'],
        resizable: ['bool', '1', '0: it can\'t be resized.'],
        movable: ['bool', '1', '0: it can\'t be moved.'],
        rotatable: ['bool', '1', '0: it can\'t be rotated.'],
        deletable: ['bool', '1', '0: it can\'t be deleted.'],
        editable: ['bool', '1', '0: its label can\'t be edited.'],
        cloneable: ['bool', '1', '0: it can\'t be duplicated.'],
        connectable: ['bool', '1', '0: connectors can\'t attach to it.'],
        locked: ['bool', '0', '1: it can\'t be selected by clicking, moved, resized or deleted.'],
        pointerEvents: ['bool', '1', '0: clicks on its empty fill go through to what is behind it.'],
        part: ['bool', '0', '1: clicking it selects its parent; it moves only with the parent.'],
        resizeWidth: ['bool', '', 'When the parent is resized: 1 resizes this cell\'s width even when its geometry is relative, 0 never.'],
        resizeHeight: ['bool', '', 'When the parent is resized: 1 resizes this cell\'s height even when its geometry is relative, 0 never.'],
        rotation: ['num', '0', 'Rotation in degrees.'],
        direction: ['enum', 'east', 'Which way the shape points.', ['east', 'south', 'west', 'north']],
        flipH: ['bool', '0', 'Mirrors the shape horizontally.'],
        flipV: ['bool', '0', 'Mirrors the shape vertically.'],
        container: ['bool', '0', 'Shapes dropped on it become its children and move with it (swimlanes are containers unless container=0).'],
        dropTarget: ['bool', '', '0: shapes dropped on it are not added to it.'],
        collapsible: ['bool', '1', 'Containers: shows the +/- icon that folds it.'],
        recursiveResize: ['bool', '1', 'Resizing the container scales its children too; 0 leaves them as they are.'],
        childLayout: ['enum', '', 'Lays the children out automatically whenever they change.', SE_LAYOUTS],
        resizeParent: ['bool', '1', 'Layouts: the container resizes to fit its children.'],
        resizeParentMax: ['bool', '1', 'stackLayout with resizeParent: the container only grows to fit, never shrinks.'],
        resizeLast: ['bool', '0', 'stackLayout: the last child stretches to fill the rest of the container. Only when resizeParent=0.'],
        horizontalStack: ['bool', '1', 'stackLayout: 1 lines the children up left to right, 0 top to bottom.'],
        stackSpacing: ['num', '0', 'stackLayout: gap between the children.'],
        gridSpacing: ['num', '10', 'siloGrid: space between the cells.'],
        gridPadding: ['num', '10', 'siloGrid: space between the cells and the container edge (below a swimlane title).'],
        gridColumns: ['num', '0', 'siloGrid: number of columns; 0 fits as many as the container width takes.'],
        gridCellWidth: ['num', '0', 'siloGrid: cell width; 0 is the widest child.'],
        gridCellHeight: ['num', '0', 'siloGrid: cell height; 0 is the tallest child.'],
        gridFit: ['bool', '0', 'siloGrid: 1 scales each child to fill its cell, keeping its aspect ratio; 0 keeps its size.'],
        stackBorder: ['num', '0', 'stackLayout: space between the container\'s edge and the children, on every side.'],
        marginTop: ['num', '0', 'stackLayout: extra space between the container\'s top (below the title) and the children.'],
        marginRight: ['num', '0', 'stackLayout: extra space between the container\'s right edge and the children.'],
        marginBottom: ['num', '0', 'stackLayout: extra space between the container\'s bottom and the children.'],
        marginLeft: ['num', '0', 'stackLayout: extra space between the container\'s left edge and the children.'],
        allowGaps: ['bool', '0', 'stackLayout: keeps the gaps you leave between children, snapped to stackUnitSize.'],
        stackUnitSize: ['num', '20', 'stackLayout with allowGaps: the step the gaps snap to.'],
        horizontalTree: ['bool', '1', 'treeLayout: 1 grows the tree to the right, 0 downwards.'],
        treeLevelDistance: ['num', '30', 'treeLayout: distance between the levels.'],
        parentPadding: ['num', '20', 'treeLayout / flowLayout: space between the container and its children.'],
        flowOrientation: ['enum', 'east', 'flowLayout: the direction the flow runs.', ['east', 'west', 'north', 'south']],
        startSize: ['num', '40', 'Swimlanes and tables: size of the title band (the children go below it). Connectors: size of the start arrow.'],
        endSize: ['num', '6', 'Connectors: size of the end arrow.'],
        footerSize: ['num', '0', 'Size of a footer band, opposite the title of a swimlane or at the bottom of a rectangle.'],
        horizontal: ['bool', '1', 'Swimlanes: 0 puts the title band on the left, the title turned.'],
        swimlaneLine: ['bool', '1', 'Swimlanes: the line between the title band and the body.'],
        shape: ['shape', '', 'The shape drawn for the cell.'],
        perimeter: ['perimeter', '', 'The outline connectors attach to.'],
        rounded: ['bool', '0', 'Rounded corners.'],
        arcSize: ['num', '', 'Corner rounding: a percentage of the size, or pixels with absoluteArcSize=1.'],
        absoluteArcSize: ['bool', '0', 'arcSize is in pixels.'],
        fillColor: ['color', '', 'Fill.'],
        gradientColor: ['color', 'none', 'Second color of a gradient fill.'],
        gradientDirection: ['enum', 'south', 'Direction of the gradient.', ['south', 'north', 'east', 'west', 'radial']],
        strokeColor: ['color', '', 'Line color.'],
        strokeWidth: ['num', '1', 'Line width.'],
        dashed: ['bool', '0', 'Dashed line.'],
        dashPattern: ['string', '', 'Dash and gap lengths, e.g. 8 4.'],
        opacity: ['num', '100', 'Opacity, 0 to 100.'],
        fillOpacity: ['num', '100', 'Fill opacity, 0 to 100.'],
        strokeOpacity: ['num', '100', 'Line opacity, 0 to 100.'],
        shadow: ['bool', '0', 'Drop shadow.'],
        glass: ['bool', '0', 'Glass effect.'],
        sketch: ['bool', '0', 'Hand-drawn look.'],
        swimlaneFillColor: ['color', 'none', 'Swimlanes: fill of the body.'],
        image: ['string', '', 'Image URL or data URI.'],
        imageWidth: ['num', '', 'Image width.'],
        imageHeight: ['num', '', 'Image height.'],
        imageAlign: ['enum', 'center', 'Horizontal alignment of the image.', ['left', 'center', 'right']],
        imageVerticalAlign: ['enum', 'middle', 'Vertical alignment of the image.', ['top', 'middle', 'bottom']],
        imageAspect: ['bool', '1', 'Keeps the image\'s aspect ratio.'],
        points: ['json', '', 'Connection points: [[x, y], ...] as fractions of the width and height.'],
        edgeStyle: ['edgeStyle', '', 'How the connector is routed.'],
        elbow: ['enum', 'horizontal', 'elbowEdgeStyle: which way the elbow runs.', ['horizontal', 'vertical']],
        curved: ['bool', '0', 'Curved connector.'],
        jettySize: ['num', 'auto', 'orthogonalEdgeStyle: length of the straight piece at each end.', ['auto']],
        startArrow: ['arrow', 'none', 'Marker at the start.'],
        endArrow: ['arrow', 'classic', 'Marker at the end.'],
        startFill: ['bool', '1', 'Fills the start marker.'],
        endFill: ['bool', '1', 'Fills the end marker.'],
        entryX: ['num', '', 'Where the connector ends on the target: a fraction of its width.'],
        entryY: ['num', '', 'Where the connector ends on the target: a fraction of its height.'],
        exitX: ['num', '', 'Where the connector starts on the source: a fraction of its width.'],
        exitY: ['num', '', 'Where the connector starts on the source: a fraction of its height.'],
        entryPerimeter: ['bool', '1', '0: the entry point is not moved onto the target\'s outline.'],
        exitPerimeter: ['bool', '1', '0: the exit point is not moved onto the source\'s outline.'],
        jumpStyle: ['enum', 'none', 'How crossing connectors are drawn.', ['none', 'arc', 'gap', 'sharp', 'line']],
        jumpSize: ['num', '6', 'Size of the line jumps.']
    };

    function propType(p) {
        switch (p.type) {
            case 'bool': return 'bool';
            case 'int': case 'float': return 'num';
            case 'color': return 'color';
            case 'enum': return 'enum';
        }
        return null;
    }

    function registryNames(registry) {
        var names = [];
        if (registry) for (var n in registry) if (Object.prototype.hasOwnProperty.call(registry, n)) names.push(n);
        return names;
    }

    /** What the editor knows about style keys: { keys: { key: { type, def, doc, values, label, rank } }, named, colors }. */
    function styleCatalog(graph, cells) {
        var keys = {}, colors = {}, named = {};

        function add(key, info, rank) {
            if (!key || !/^[A-Za-z_][\w.\-]*$/.test(key)) return;
            var k = keys[key];
            if (!k) k = keys[key] = { key: key, type: null, def: undefined, doc: '', values: null, label: '', rank: rank };
            if (!k.type && info.type) k.type = info.type;
            if (k.def === undefined && info.def !== undefined && info.def !== null && info.def !== '' && typeof info.def !== 'object' && typeof info.def !== 'function')
                k.def = String(info.def);
            if (!k.doc && info.doc) k.doc = info.doc;
            if (!k.values && info.values && info.values.length) k.values = info.values;
            if (!k.label && info.label) k.label = info.label;
            k.rank = Math.min(k.rank, rank);
        }

        function fromProperties(list) {
            (list || []).forEach(function (p) {
                if (!p || !p.name || p.type === 'separator') return;
                add(p.name, {
                    type: propType(p), def: p.defVal, label: p.dispName,
                    values: p.type === 'enum' && p.enumList ? p.enumList.map(function (e) { return String(e.val); }) : null
                }, 1);
            });
        }

        for (var d in STYLE_DOCS) add(d, { type: STYLE_DOCS[d][0], def: STYLE_DOCS[d][1], doc: STYLE_DOCS[d][2], values: STYLE_DOCS[d][3] }, 0);
        fromProperties(window.Editor && window.Editor.commonVertexProperties);
        fromProperties(window.Editor && window.Editor.commonEdgeProperties);
        cells.forEach(function (cell) {
            var style = graph.getCellStyle(cell) || {};
            var shape = style.shape && window.mxCellRenderer && window.mxCellRenderer.defaultShapes[style.shape];
            if (shape && shape.prototype && shape.prototype.customProperties) fromProperties(shape.prototype.customProperties);
        });
        for (var c in window.mxConstants)
            if (/^STYLE_/.test(c) && typeof window.mxConstants[c] === 'string') add(window.mxConstants[c], {}, 2);

        // keys and colors this diagram already uses
        var model = graph.getModel();
        for (var id in model.cells) {
            var own = parseStyle(model.cells[id].style).own;
            for (var k in own) {
                add(k, {}, 3);
                if (/Color$/.test(k) && /^#[0-9a-f]{3,8}$/i.test(own[k])) {
                    var color = own[k].toLowerCase();
                    colors[color] = (colors[color] || 0) + 1;
                }
            }
        }

        var styles = graph.getStylesheet().styles || {};
        for (var n in styles) if (n !== 'defaultVertex' && n !== 'defaultEdge') named[n] = styles[n];

        return {
            keys: keys,
            named: named,
            colors: Object.keys(colors).sort(function (a, b) { return colors[b] - colors[a]; }).slice(0, 24),
            lists: {}
        };
    }

    /** The values a key takes, for completion (empty: anything). */
    function valuesFor(info, catalog) {
        if (!info) return [];
        var lists = catalog.lists;
        switch (info.type) {
            case 'bool': return ['0', '1'];
            case 'color': return ['none', 'default'].concat(catalog.colors);
            case 'font': return SE_FONTS;
            case 'shape':
                return lists.shape || (lists.shape = registryNames(window.mxCellRenderer && window.mxCellRenderer.defaultShapes)
                    .concat(registryNames(window.mxStencilRegistry && window.mxStencilRegistry.stencils)).sort());
            case 'perimeter':
                return lists.perimeter || (lists.perimeter = registryNames(window.mxStyleRegistry && window.mxStyleRegistry.values)
                    .filter(function (n) { return /Perimeter$/.test(n); }).sort());
            case 'edgeStyle':
                return lists.edgeStyle || (lists.edgeStyle = ['none'].concat(registryNames(window.mxStyleRegistry && window.mxStyleRegistry.values)
                    .filter(function (n) { return /EdgeStyle$/.test(n); }).sort()));
            case 'arrow':
                return lists.arrow || (lists.arrow = ['none'].concat(registryNames(window.mxMarker && window.mxMarker.markers).sort()));
        }
        return info.values || [];
    }

    function isNumber(v) { return /^-?(\d+\.?\d*|\.\d+)$/.test(v); }

    function isColor(v) {
        if (/^#([0-9a-f]{3,4}|[0-9a-f]{6}|[0-9a-f]{8})$/i.test(v) || /^(none|default|inherit)$/.test(v)) return true;
        try { return !!(window.CSS && window.CSS.supports && window.CSS.supports('color', v)); } catch (e) { return false; }
    }

    /** What is wrong with a value for a key: null, or { level, text }. */
    function checkValue(info, value, catalog) {
        var key = info.key;
        if (value === '') return { level: 'warning', text: 'Empty value: ' + key + ' is set to an empty string. Remove the token to use the default.' };
        var list = valuesFor(info, catalog);
        switch (info.type) {
            case 'bool':
                return value === '0' || value === '1' ? null : { level: 'warning', text: key + ' takes 0 or 1.' };
            case 'num':
                if (list.indexOf(value) >= 0) return null;
                if (!isNumber(value)) return { level: 'warning', text: key + ' takes a number' + (list.length ? ' or ' + list.join(', ') : '') + '.' };
                if (SE_SPACING_KEYS.indexOf(key) >= 0 && value.indexOf('.') >= 0)
                    return { level: 'info', text: 'Only the whole number is used: draw.io reads ' + key + ' as ' + parseInt(value, 10) + '.' };
                return null;
            case 'padding':
                return /^-?[\d.]+(\s+-?[\d.]+){0,3}$/.test(value) ? null : { level: 'warning', text: key + ' takes 1 to 4 numbers (top right bottom left).' };
            case 'color':
                return isColor(value) ? null : { level: 'warning', text: '\'' + value + '\' is not a color (#rrggbb, a color name, none or default).' };
            case 'enum':
                return list.indexOf(value) >= 0 ? null : { level: 'warning', text: '\'' + value + '\' is not a value of ' + key + ': ' + list.join(', ') + '.' };
            case 'shape':
                return list.indexOf(value) >= 0 || /^mxgraph\./.test(value) || /^stencil\(/.test(value) ? null
                    : { level: 'info', text: 'No shape \'' + value + '\' is loaded (a shape library may add it); draw.io draws a rectangle otherwise.' };
            case 'perimeter': case 'edgeStyle': case 'arrow':
                return list.indexOf(value) >= 0 ? null : { level: 'warning', text: '\'' + value + '\' is not a known ' + key + ' value.' };
            case 'json':
                try { JSON.parse(value); return null; } catch (e) { return { level: 'error', text: 'Not valid JSON: ' + e.message }; }
        }
        return null;
    }

    function editDistance(a, b) {
        var prev = [], cur, i, j;
        for (j = 0; j <= b.length; j++) prev[j] = j;
        for (i = 1; i <= a.length; i++) {
            cur = [i];
            for (j = 1; j <= b.length; j++)
                cur[j] = Math.min(prev[j] + 1, cur[j - 1] + 1, prev[j - 1] + (a.charAt(i - 1) === b.charAt(j - 1) ? 0 : 1));
            prev = cur;
        }
        return prev[b.length];
    }

    /** The known key closest to a mistyped one (null: none close). */
    function suggestKey(key, catalog) {
        var lower = key.toLowerCase(), best = null, bestScore = Math.max(1, Math.min(3, Math.floor(key.length / 4)));
        for (var k in catalog.keys) {
            if (k.toLowerCase() === lower) return k;
            if (catalog.keys[k].rank > 2) continue;
            var score = editDistance(lower, k.toLowerCase());
            if (score <= bestScore) { best = k; bestScore = score; }
        }
        return best;
    }

    /** A value as draw.io should get it: JSON without its formatting whitespace, other values on one line. */
    function normalizeValue(raw) {
        var v = raw.replace(/^\s+|\s+$/g, '');
        if (!/^[\[{]/.test(v)) return v.replace(/\s*\n\s*/g, '');
        var out = '', quoted = false;
        for (var i = 0; i < v.length; i++) {
            var c = v.charAt(i);
            if (c === '"' && v.charAt(i - 1) !== '\\') quoted = !quoted;
            if (!quoted && /\s/.test(c)) continue;
            out += c;
        }
        return out;
    }

    /** The tokens of the editor's text, with their positions. Like draw.io, ';' always ends a token. */
    function parseStyleText(text) {
        var tokens = [], i = 0, n = text.length;
        for (;;) {
            var semi = text.indexOf(';', i);
            var end = semi < 0 ? n : semi;
            var s = i, e = end;
            while (s < e && /\s/.test(text.charAt(s))) s++;
            while (e > s && /\s/.test(text.charAt(e - 1))) e--;
            if (e > s) {
                var raw = text.substring(s, e);
                var eq = raw.indexOf('=');
                var t = { start: s, end: e, semi: semi };
                if (eq < 0) {
                    t.named = true;
                    t.key = raw;
                    t.keyStart = s;
                    t.keyEnd = e;
                } else {
                    var ke = s + eq;
                    while (ke > s && /\s/.test(text.charAt(ke - 1))) ke--;
                    var vs = s + eq + 1;
                    while (vs < e && /\s/.test(text.charAt(vs))) vs++;
                    t.key = text.substring(s, ke);
                    t.keyStart = s;
                    t.keyEnd = ke;
                    t.eq = s + eq;
                    t.valueStart = vs;
                    t.valueEnd = e;
                    t.rawValue = text.substring(vs, e);
                    t.value = normalizeValue(t.rawValue);
                }
                tokens.push(t);
            }
            if (semi < 0) break;
            i = semi + 1;
        }
        return tokens;
    }

    function serializeTokens(tokens) {
        var parts = tokens.map(function (t) { return t.named ? t.key : t.key + '=' + t.value; });
        return parts.length ? parts.join(';') + ';' : '';
    }

    /** The edited tokens as { key: value } (the last one wins), and the named styles. */
    function tokensToStyle(tokens) {
        var own = {}, named = [];
        tokens.forEach(function (t) {
            if (t.named) named.push(t.key);
            else own[t.key] = t.value;
        });
        return { own: own, named: named };
    }

    /** A style string laid out one token per line; long JSON values get one element per line. */
    function formatStyleText(text) {
        return parseStyleText(text).map(function (t) {
            if (t.named) return t.key + ';';
            var v = t.value;
            if (/^[\[{]/.test(v) && v.length > 48) {
                try {
                    var json = JSON.parse(v);
                    if (Array.isArray(json))
                        v = '[\n' + json.map(function (x) { return SE_INDENT + JSON.stringify(x); }).join(',\n') + '\n]';
                    else if (json && typeof json === 'object')
                        v = '{\n' + Object.keys(json).map(function (k) { return SE_INDENT + JSON.stringify(k) + ':' + JSON.stringify(json[k]); }).join(',\n') + '\n}';
                } catch (e) { /* left as it is: the checks report it */ }
            }
            return t.key + '=' + v + ';';
        }).join('\n');
    }

    function lineOf(text, pos) {
        var line = 1;
        for (var i = 0; i < pos; i++) if (text.charCodeAt(i) === 10) line++;
        return line;
    }

    /** Problems: [{ start, end, level: error | warning | info, text, fix?: { start, end, text, label } }]. */
    function checkStyleText(text, tokens, catalog) {
        var problems = [], last = {};

        function report(start, end, level, message, fix) {
            problems.push({ start: start, end: Math.max(end, start + 1), level: level, text: message, fix: fix || null });
        }

        tokens.forEach(function (t) {
            if (t.named) {
                if (/\s/.test(t.key)) {
                    var gap = t.start + t.key.search(/\s/);
                    report(t.start, t.end, 'error', 'Missing \';\': "' + t.key.replace(/\s+/g, ' ') + '" is two tokens.',
                        { start: gap, end: gap, text: ';', label: 'Insert ;' });
                } else if (catalog.keys[t.key] && !catalog.named[t.key]) {
                    report(t.start, t.end, 'warning', t.key + ' is a style key: it needs a value (' + t.key + '=...).',
                        { start: t.end, end: t.end, text: '=', label: 'Add =' });
                } else if (!catalog.named[t.key]) {
                    report(t.start, t.end, 'warning', 'There is no named style \'' + t.key + '\' in this diagram\'s stylesheet: it does nothing.');
                }
                return;
            }

            if (!t.key) {
                report(t.start, t.eq + 1, 'error', 'A value without a key.');
                return;
            }

            // a line without its ';': the next token ran into the value
            var newline = t.rawValue.search(/\n/);
            if (newline >= 0 && !/^[\[{]/.test(t.rawValue)) {
                var at = t.valueStart + newline;
                while (at > t.valueStart && /[ \t]/.test(text.charAt(at - 1))) at--;
                report(t.valueStart, t.valueEnd, 'error', 'Missing \';\' at the end of the line: the next line is part of this value.',
                    { start: at, end: at, text: ';', label: 'Insert ;' });
                return;
            }

            if (!/^[A-Za-z_][\w.\-:]*$/.test(t.key)) {
                report(t.keyStart, t.keyEnd, 'error', '\'' + t.key + '\' is not a valid key.');
                return;
            }

            if (last[t.key]) {
                var earlier = last[t.key];
                report(earlier.keyStart, earlier.keyEnd, 'warning', t.key + ' is set again on line ' + lineOf(text, t.start) + ': this one is ignored.');
            }
            last[t.key] = t;

            if (/^[\[{]/.test(t.value)) {
                var depth = 0;
                for (var i = 0; i < t.value.length; i++) {
                    var c = t.value.charAt(i);
                    if (c === '[' || c === '{') depth++;
                    else if (c === ']' || c === '}') depth--;
                    if (depth < 0) break;
                }
                if (depth !== 0) {
                    report(t.valueStart, t.valueEnd, 'error', 'Unbalanced brackets in the value of ' + t.key + '.');
                    return;
                }
            }

            var info = catalog.keys[t.key];
            if (!info) {
                var guess = suggestKey(t.key, catalog);
                var sameButCase = guess && guess.toLowerCase() === t.key.toLowerCase();
                report(t.keyStart, t.keyEnd, sameButCase || guess ? 'warning' : 'info',
                    'Unknown key \'' + t.key + '\'' + (guess ? ': did you mean ' + guess + '?' : ': draw.io keeps it, but nothing built in reads it.'),
                    guess ? { start: t.keyStart, end: t.keyEnd, text: guess, label: 'Use ' + guess } : null);
                return;
            }

            var bad = checkValue(info, t.value, catalog);
            if (bad) report(t.valueStart, Math.max(t.valueEnd, t.valueStart + 1), bad.level, bad.text);
        });

        return problems;
    }

    function escapeHtml(s) {
        return s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
    }

    /** The highlighted copy of the text that sits behind the (transparent) textarea; marks the caret and the ghost completion. */
    function highlightStyleText(text, tokens, problems, catalog, caret, ghost) {
        var marks = [];

        function mark(start, end, cls, css) { if (end > start) marks.push({ start: start, end: end, cls: cls, css: css || '' }); }

        tokens.forEach(function (t) {
            if (t.named) {
                mark(t.keyStart, t.keyEnd, catalog.named[t.key] ? 'se-n' : 'se-n se-unknown');
            } else {
                var info = catalog.keys[t.key];
                mark(t.keyStart, t.keyEnd, info ? 'se-k' : 'se-k se-unknown');
                mark(t.eq, t.eq + 1, 'se-p');
                var type = info && info.type;
                var v = t.value, cls = 'se-v', css = '';
                if (/^[\[{]/.test(v)) cls = 'se-j';
                else if (type === 'color' && isColor(v) && !/^(none|default|inherit)$/.test(v)) { cls = 'se-c'; css = 'border-bottom-color:' + v; }
                else if (isNumber(v)) cls = 'se-num';
                else if (type === 'enum' || type === 'shape' || type === 'perimeter' || type === 'edgeStyle' || type === 'arrow' || /^(none|default)$/.test(v)) cls = 'se-e';
                mark(t.valueStart, t.valueEnd, cls, css);
            }
            if (t.semi >= 0) mark(t.semi, t.semi + 1, 'se-p');
        });

        problems.forEach(function (p) { mark(p.start, Math.min(p.end, text.length), 'se-' + p.level); });

        var cuts = { 0: true };
        cuts[text.length] = true;
        cuts[caret] = true;
        marks.forEach(function (m) { cuts[m.start] = true; cuts[m.end] = true; });
        var points = Object.keys(cuts).map(Number).filter(function (x) { return x >= 0 && x <= text.length; }).sort(function (a, b) { return a - b; });

        var html = '';
        for (var i = 0; i < points.length; i++) {
            var at = points[i];
            if (at === caret) html += '<span class="se-caret"></span>' + (ghost ? '<span class="se-ghost">' + escapeHtml(ghost) + '</span>' : '');
            if (i === points.length - 1) break;
            var next = points[i + 1];
            var classes = [], css = '';
            for (var m = 0; m < marks.length; m++) {
                if (marks[m].start <= at && marks[m].end >= next) {
                    classes.push(marks[m].cls);
                    if (marks[m].css) css += marks[m].css + ';';
                }
            }
            var chunk = escapeHtml(text.substring(at, next));
            html += classes.length ? '<span class="' + classes.join(' ') + '"' + (css ? ' style="' + css + '"' : '') + '>' + chunk + '</span>' : chunk;
        }
        return html + '\n ';
    }

    /** What can be completed at the caret: { kind: key | value, from, to, prefix, key?, hasEq? } or null. */
    function completionContext(text, caret) {
        var s = text.lastIndexOf(';', caret - 1) + 1;
        var e = text.indexOf(';', caret);
        if (e < 0) e = text.length;
        var eq = text.indexOf('=', s);
        if (eq >= e) eq = -1;
        var lead = s;
        while (lead < caret && /\s/.test(text.charAt(lead))) lead++;

        if (eq < 0 || caret <= eq) {
            var prefix = text.substring(lead, caret);
            if (/[^\w.\-]/.test(prefix)) return null;
            var to = caret;
            while (to < text.length && /[\w.\-]/.test(text.charAt(to))) to++;
            return { kind: 'key', from: lead, to: to, prefix: prefix, hasEq: eq >= 0 };
        }

        var key = text.substring(lead, eq).replace(/\s+$/, '');
        var from = eq + 1;
        while (from < caret && /[ \t]/.test(text.charAt(from))) from++;
        var valuePrefix = text.substring(from, caret);
        if (/\n/.test(valuePrefix) || /^[\[{]/.test(valuePrefix)) return null;
        var end = caret;
        while (end < e && text.charAt(end) !== '\n') end++;
        while (end > caret && /\s/.test(text.charAt(end - 1))) end--;
        return { kind: 'value', key: key, from: from, to: end, prefix: valuePrefix };
    }

    /** The completion items for a context: [{ text, insert, detail, kind, set }]. */
    function completionItems(ctx, catalog, tokens, explicit) {
        var prefix = ctx.prefix.toLowerCase();
        var items = [];

        function score(name) {
            var lower = name.toLowerCase();
            if (!prefix) return 1;
            if (lower.indexOf(prefix) === 0) return 0;
            // camel-case humps: "sT" finds spacingTop
            var humps = name.replace(/[a-z0-9]+/g, '').toLowerCase();
            if (humps.indexOf(prefix) === 0 || (name.charAt(0) + humps).toLowerCase().indexOf(prefix) === 0) return 1;
            return lower.indexOf(prefix) > 0 ? 2 : -1;
        }

        if (ctx.kind === 'key') {
            var used = {};
            tokens.forEach(function (t) { used[t.key] = true; });
            for (var key in catalog.keys) {
                var info = catalog.keys[key];
                var sc = score(key);
                if (sc < 0) continue;
                items.push({
                    text: key, kind: 'key', score: sc, rank: info.rank, set: !!used[key],
                    detail: (info.type || '') + (info.def !== undefined && info.def !== '' ? ' = ' + info.def : '')
                });
            }
            for (var name in catalog.named) {
                var s2 = score(name);
                if (s2 < 0) continue;
                items.push({ text: name, kind: 'named', score: s2, rank: 1, set: !!used[name], detail: 'named style' });
            }
            if (!explicit && !prefix) return [];
        } else {
            var known = catalog.keys[ctx.key];
            valuesFor(known, catalog).forEach(function (v, index) {
                var s3 = score(v);
                if (s3 >= 0) items.push({ text: v, kind: 'value', score: s3, rank: index, detail: known.def === v ? 'default' : '' });
            });
        }

        items.sort(function (a, b) {
            return a.score - b.score || (a.set ? 1 : 0) - (b.set ? 1 : 0) || a.rank - b.rank ||
                (ctx.kind === 'value' ? 0 : a.text.length - b.text.length) || (a.text < b.text ? -1 : a.text > b.text ? 1 : 0);
        });
        if (items.length === 1 && items[0].text === ctx.prefix && !explicit) return [];
        return items.slice(0, 80);
    }

    var SE_CSS =
        '.se-root{display:flex;flex-direction:column;width:100%;height:100%;box-sizing:border-box;font:12px Helvetica,Arial,sans-serif;min-height:0;}' +
        '.se-root *{box-sizing:border-box;}' +
        '.se-head{display:flex;align-items:center;gap:8px;margin:0 0 8px;}' +
        '.se-title{font-weight:bold;font-size:14px;display:flex;align-items:center;gap:6px;}' +
        '.se-sub{opacity:.65;flex:1 1 auto;min-width:0;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;}' +
        '.se-body{display:flex;gap:10px;flex:1 1 auto;min-height:0;}' +
        '.se-left{display:flex;flex-direction:column;flex:1 1 auto;min-width:0;min-height:0;gap:6px;}' +
        '.se-right{display:flex;flex-direction:column;flex:0 0 380px;min-height:0;gap:6px;}' +
        '.se-code{position:relative;flex:1 1 auto;min-height:120px;border:1px solid rgba(128,128,128,.45);border-radius:4px;overflow:hidden;background:rgba(128,128,128,.06);}' +
        '.se-code pre,.se-code textarea{position:absolute;left:0;top:0;width:100%;height:100%;margin:0;border:0;padding:8px 10px;' +
            'font:12px/18px Consolas,"Cascadia Mono","Courier New",monospace;tab-size:4;white-space:pre-wrap;overflow-wrap:anywhere;word-break:normal;overflow-y:scroll;overflow-x:hidden;}' +
        '.se-code pre{pointer-events:none;color:inherit;}' +
        '.se-code textarea{background:transparent;color:transparent;resize:none;outline:none;}' +
        '.se-code textarea::selection{background:rgba(66,133,244,.35);color:transparent;}' +
        '.se-k{color:var(--se-key);}.se-n{color:var(--se-named);font-style:italic;}.se-p{color:var(--se-punct);}' +
        '.se-num{color:var(--se-num);}.se-e{color:var(--se-enum);}.se-j{color:var(--se-json);}.se-v{color:inherit;}' +
        '.se-c{border-bottom:3px solid transparent;box-shadow:0 1px 0 rgba(128,128,128,.7);}' +
        '.se-unknown{text-decoration:underline dotted;text-underline-offset:3px;}' +
        '.se-error{text-decoration:underline wavy #e53935;text-underline-offset:3px;text-decoration-skip-ink:none;}' +
        '.se-warning{text-decoration:underline wavy #f4a100;text-underline-offset:3px;text-decoration-skip-ink:none;}' +
        '.se-info{text-decoration:underline dotted #3d8bfd;text-underline-offset:3px;}' +
        '.se-caret{display:inline;}.se-ghost{opacity:.4;}' +
        '.se-tokeninfo{min-height:36px;max-height:64px;overflow:auto;padding:4px 8px;border-radius:4px;background:rgba(128,128,128,.1);line-height:1.4;}' +
        '.se-tokeninfo code{font-family:Consolas,monospace;font-weight:bold;}' +
        '.se-problems{max-height:96px;overflow:auto;}' +
        '.se-problem{display:flex;align-items:center;gap:6px;padding:2px 4px;border-radius:3px;cursor:pointer;}' +
        '.se-problem:hover{background:rgba(122,79,214,.14);}' +
        '.se-dot{flex:0 0 auto;width:14px;height:14px;border-radius:7px;color:#fff;font:bold 10px/14px Arial;text-align:center;}' +
        '.se-dot.error{background:#e53935;}.se-dot.warning{background:#f4a100;}.se-dot.info{background:#3d8bfd;}.se-dot.noop{background:#9e9e9e;}' +
        '.se-dot.behavior{background:#7a4fd6;}.se-dot.change{background:#00897b;}' +
        '.se-fix{margin-left:auto;font-size:11px;line-height:16px;height:18px;padding:0 6px;cursor:pointer;border:1px solid rgba(128,128,128,.5);border-radius:3px;background:transparent;color:inherit;}' +
        '.se-fix:hover{background:rgba(122,79,214,.16);}' +
        '.se-preview{position:relative;flex:1 1 auto;min-height:160px;border:1px solid rgba(128,128,128,.45);border-radius:4px;overflow:hidden;}' +
        '.se-legend{position:absolute;left:4px;bottom:3px;font-size:10px;opacity:.75;pointer-events:none;display:flex;gap:8px;flex-wrap:wrap;}' +
        '.se-legend i{display:inline-block;width:12px;height:0;border-top:2px dashed;vertical-align:middle;margin-right:3px;}' +
        '.se-effects{max-height:170px;overflow:auto;border-top:1px solid rgba(128,128,128,.3);padding-top:4px;}' +
        '.se-effect{display:flex;gap:6px;align-items:flex-start;padding:2px 2px;line-height:1.35;}' +
        '.se-effect .se-dot{margin-top:1px;}' +
        '.se-effect.se-changed{background:rgba(0,137,123,.14);border-radius:3px;}' +
        '.se-chip{font-family:Consolas,monospace;font-size:10px;padding:0 3px;border-radius:3px;background:rgba(128,128,128,.18);cursor:pointer;}' +
        '.se-foot{display:flex;align-items:center;gap:8px;margin-top:8px;}' +
        '.se-status{flex:1 1 auto;opacity:.8;}' +
        '.se-popup{position:fixed;z-index:2147483000;min-width:220px;max-width:420px;max-height:230px;overflow:auto;border-radius:6px;padding:3px 0;' +
            'box-shadow:0 6px 22px rgba(0,0,0,.28);border:1px solid rgba(128,128,128,.45);font:12px Consolas,"Cascadia Mono",monospace;}' +
        '.se-item{display:flex;gap:8px;align-items:center;padding:2px 8px;cursor:pointer;white-space:nowrap;}' +
        '.se-item.se-sel{background:rgba(66,133,244,.3);}' +
        '.se-item b{font-weight:bold;}.se-item .se-d{margin-left:auto;opacity:.6;font-size:11px;padding-left:12px;}' +
        '.se-item .se-kind{width:14px;text-align:center;opacity:.75;}' +
        '.se-item.se-set{opacity:.6;}' +
        '.se-bm{font:10px Consolas,monospace;text-align:center;user-select:none;}' +
        '.se-bm .se-band{display:grid;grid-template-columns:auto 1fr auto;grid-template-rows:auto 1fr auto;border:1px dashed rgba(128,128,128,.7);padding:0 2px;position:relative;line-height:11px;}' +
        '.se-bm .se-cap{position:absolute;left:3px;top:1px;font-size:9px;opacity:.8;}' +
        '.se-bm .se-t{grid-column:2;grid-row:1;}.se-bm .se-l{grid-column:1;grid-row:2;align-self:center;padding:0 3px;}' +
        '.se-bm .se-r{grid-column:3;grid-row:2;align-self:center;padding:0 3px;}.se-bm .se-b{grid-column:2;grid-row:3;}' +
        '.se-bm .se-in{grid-column:2;grid-row:2;}' +
        '.se-bm .se-val{cursor:pointer;padding:0 2px;border-radius:2px;min-height:12px;}.se-bm .se-val:hover{outline:1px solid #7a4fd6;}' +
        '.se-bm .se-zero{opacity:.45;}' +
        '.se-bm .se-content{padding:2px;border:1px solid rgba(61,139,253,.8);background:rgba(61,139,253,.25);}' +
        '@keyframes se-pulse{0%{opacity:1;filter:drop-shadow(0 0 0 #ff2d95);}30%{opacity:1;filter:drop-shadow(0 0 4px #ff2d95);}100%{filter:none;}}' +
        '.se-pulse{animation:se-pulse 1.4s ease-out 1;}' +
        '@keyframes se-flash{0%{background:rgba(255,45,149,.45);}100%{background:transparent;}}' +
        '.se-flash{animation:se-flash 1.4s ease-out 1;}';

    function installStyleEditorCss() {
        if (document.getElementById('silo-style-editor-css')) return;
        var tag = document.createElement('style');
        tag.id = 'silo-style-editor-css';
        tag.textContent = SE_CSS;
        document.head.appendChild(tag);
    }

    // ---- the preview -------------------------------------------------------------------------------------------------

    var SVG_NS = 'http://www.w3.org/2000/svg';
    var SE_COLORS = {
        before: '#8a8a8a', perimeter: '#f08c00', spacing: '#43a047', label: '#00897b', text: '#3d8bfd', title: '#8e24aa',
        margin: '#f08c00', border: '#c9a400', gap: '#d81b60', autosize: '#7a4fd6', relative: '#00897b', example: '#9e9e9e'
    };

    function num(style, key, def) {
        var v = parseFloat(style[key]);
        return isNaN(v) ? def : v;
    }

    function flag(style, key, def) {
        var v = style[key];
        return v === undefined || v === null ? def : String(v) === '1';
    }

    /**
     * The preview of one cell's edited style: a scratch Graph with a copy of the cell (and its parent and children) under an
     * SVG that marks what the layout tokens did. update(tokens) redraws it and returns { notes, box }.
     */
    function createStylePreview(ui, cell, area) {
        var graph = ui.editor.graph;
        var model = graph.getModel();
        var view = graph.view;
        var parent = model.getParent(cell);
        var parentIsVertex = model.isVertex(parent);
        var isEdge = model.isEdge(cell);

        var host = document.createElement('div');
        host.style.cssText = 'position:absolute;left:0;top:0;right:0;bottom:0;overflow:hidden;';
        var bg = graph.container ? getComputedStyle(graph.container).backgroundColor : '';
        if (bg && !/rgba\(.*,\s*0\)$/.test(bg) && bg !== 'transparent') host.style.background = bg;
        area.appendChild(host);

        var scratch = new window.Graph(host, null, null, graph.getStylesheet());
        guard('gridLayout.preview', function () { installGridLayout(scratch); });
        scratch.setEnabled(false);
        scratch.gridEnabled = graph.gridEnabled;
        scratch.gridSize = graph.gridSize;
        scratch.foldingEnabled = graph.foldingEnabled;
        if (typeof scratch.setTooltips === 'function') scratch.setTooltips(false);

        var overlay = document.createElementNS(SVG_NS, 'svg');
        overlay.style.cssText = 'position:absolute;left:0;top:0;width:100%;height:100%;pointer-events:none;overflow:visible;';
        area.appendChild(overlay);

        var legend = document.createElement('div');
        legend.className = 'se-legend';
        area.appendChild(legend);

        /** Where a cell of the real diagram is now, in absolute (unscaled) coordinates. */
        function absBounds(c) {
            var st = view.getState(c);
            if (st) {
                var s = view.scale, t = view.translate;
                return new window.mxRectangle(st.x / s - t.x, st.y / s - t.y, st.width / s, st.height / s);
            }
            var g = model.getGeometry(c);
            return g ? new window.mxRectangle(g.x, g.y, g.width, g.height) : null;
        }

        function originOf(c) {
            var st = c ? view.getState(c) : null;
            return st && st.origin ? st.origin : new window.mxPoint(0, 0);
        }

        /** Copies the cell into the scratch graph with the given style and runs the layouts; the copies, paired with their originals. */
        function build(style, examples) {
            var sm = scratch.getModel();
            var pairs = [], target = null, root = null;

            sm.beginUpdate();
            try {
                sm.clear();
                var layer = scratch.getDefaultParent();

                if (isEdge) {
                    var ends = [model.getTerminal(cell, true), model.getTerminal(cell, false)];
                    var copies = ends.map(function (end) {
                        if (!end) return null;
                        var copy = model.cloneCell(end, false);
                        var b = absBounds(end);
                        copy.setGeometry(new window.mxGeometry(b.x, b.y, b.width, b.height));
                        sm.add(layer, copy);
                        pairs.push({ orig: end, copy: copy });
                        return copy;
                    });
                    target = model.cloneCell(cell, false);
                    target.setStyle(style);
                    var g = target.geometry ? target.geometry.clone() : new window.mxGeometry();
                    var o = originOf(parent);
                    if (g.sourcePoint) g.sourcePoint = new window.mxPoint(g.sourcePoint.x + o.x, g.sourcePoint.y + o.y);
                    if (g.targetPoint) g.targetPoint = new window.mxPoint(g.targetPoint.x + o.x, g.targetPoint.y + o.y);
                    if (g.points) g.points = g.points.map(function (p) { return new window.mxPoint(p.x + o.x, p.y + o.y); });
                    target.setGeometry(g);
                    sm.add(layer, target);
                    if (copies[0]) sm.setTerminal(target, copies[0], true);
                    if (copies[1]) sm.setTerminal(target, copies[1], false);
                    pairs.push({ orig: cell, copy: target });
                } else {
                    var top = parentIsVertex ? parent : cell;
                    root = model.cloneCell(top, true);
                    (function walk(orig, copy) {
                        pairs.push({ orig: orig, copy: copy });
                        if (orig === cell) target = copy;
                        for (var i = 0; i < model.getChildCount(orig) && i < copy.getChildCount(); i++)
                            walk(model.getChildAt(orig, i), copy.getChildAt(i));
                    })(top, root);

                    var b = absBounds(top);
                    var rg = root.geometry ? root.geometry.clone() : new window.mxGeometry();
                    rg.relative = false;
                    rg.x = b.x;
                    rg.y = b.y;
                    if (!root.geometry || root.geometry.relative) { rg.width = b.width; rg.height = b.height; }
                    root.setGeometry(rg);
                    target.setStyle(style);

                    // a layout with nothing to lay out gets example children, so what it does shows
                    if (examples) {
                        for (var n = 0; n < 3; n++) {
                            var ex = new window.mxCell(String(n + 1), new window.mxGeometry(0, 0, 50 + n * 12, 22 + n * 4), 'rounded=0;whiteSpace=wrap;html=1;dashed=1;');
                            ex.setVertex(true);
                            ex.siloExample = true;
                            target.insert(ex);
                        }
                    }
                    sm.add(layer, root);
                }
            } finally {
                sm.endUpdate();
            }

            // the layouts as draw.io runs them when the style is applied (bottom-up, then top-down)
            if (root && scratch.layoutManager) {
                var all = [];
                (function collect(c) {
                    all.push(c);
                    for (var i = 0; i < sm.getChildCount(c); i++) collect(sm.getChildAt(c, i));
                })(root);
                sm.beginUpdate();
                try {
                    if (typeof scratch.layoutManager.executeLayoutForCells === 'function') scratch.layoutManager.executeLayoutForCells(all);
                    else all.forEach(function (c) { scratch.layoutManager.executeLayout(c, false); });
                } finally {
                    sm.endUpdate();
                }
            }

            return { pairs: pairs, target: target, root: root };
        }

        // ---- drawing helpers (screen coordinates)

        var changedKeys = {};

        function el(name, attrs, keys, title) {
            var e = document.createElementNS(SVG_NS, name);
            for (var a in attrs) e.setAttribute(a, attrs[a]);
            if (keys && keys.length) {
                e.setAttribute('data-keys', keys.join(' '));
                if (keys.some(function (k) { return changedKeys[k] || (k === '*' && changedKeys['*']); })) e.setAttribute('class', 'se-pulse');
            }
            if (title) {
                var t = document.createElementNS(SVG_NS, 'title');
                t.textContent = title;
                e.appendChild(t);
            }
            overlay.appendChild(e);
            return e;
        }

        function box(x, y, w, h, color, opts, keys, title) {
            opts = opts || {};
            return el('rect', {
                x: x, y: y, width: Math.max(0, w), height: Math.max(0, h), fill: opts.fill || 'none', 'fill-opacity': opts.fillOpacity || 0.18,
                stroke: opts.stroke === false ? 'none' : color, 'stroke-width': opts.width || 1.2, 'stroke-dasharray': opts.dash || '',
                rx: opts.rx || 0
            }, keys, title);
        }

        function label(x, y, text, color, keys, anchor) {
            var t = el('text', {
                x: x, y: y, fill: color, 'font-size': 10, 'font-family': 'Consolas,monospace', 'text-anchor': anchor || 'middle',
                'dominant-baseline': 'middle', style: 'stroke:var(--se-halo);stroke-width:3px;paint-order:stroke;', 'font-weight': 'bold'
            }, keys);
            t.textContent = text;
            return t;
        }

        function line(x1, y1, x2, y2, color, keys, dash, arrows) {
            var l = el('line', { x1: x1, y1: y1, x2: x2, y2: y2, stroke: color, 'stroke-width': 1.2, 'stroke-dasharray': dash || '' }, keys);
            if (arrows) {
                l.setAttribute('marker-start', 'url(#se-arrow-' + color.substring(1) + ')');
                l.setAttribute('marker-end', 'url(#se-arrow-' + color.substring(1) + ')');
            }
            return l;
        }

        function defs() {
            var d = document.createElementNS(SVG_NS, 'defs');
            for (var name in SE_COLORS) {
                var c = SE_COLORS[name];
                var id = 'se-arrow-' + c.substring(1);
                if (d.querySelector('#' + id)) continue;
                var m = document.createElementNS(SVG_NS, 'marker');
                m.setAttribute('id', id);
                m.setAttribute('viewBox', '0 0 10 10');
                m.setAttribute('refX', '5');
                m.setAttribute('refY', '5');
                m.setAttribute('markerWidth', '6');
                m.setAttribute('markerHeight', '6');
                m.setAttribute('orient', 'auto-start-reverse');
                var p = document.createElementNS(SVG_NS, 'path');
                p.setAttribute('d', 'M0,1 L9,5 L0,9 z');
                p.setAttribute('fill', c);
                m.appendChild(p);
                d.appendChild(m);
            }
            var hatch = document.createElementNS(SVG_NS, 'pattern');
            hatch.setAttribute('id', 'se-hatch');
            hatch.setAttribute('width', '6');
            hatch.setAttribute('height', '6');
            hatch.setAttribute('patternUnits', 'userSpaceOnUse');
            hatch.setAttribute('patternTransform', 'rotate(45)');
            var hl = document.createElementNS(SVG_NS, 'line');
            hl.setAttribute('x1', '0');
            hl.setAttribute('y1', '0');
            hl.setAttribute('x2', '0');
            hl.setAttribute('y2', '6');
            hl.setAttribute('stroke', SE_COLORS.title);
            hl.setAttribute('stroke-width', '2');
            hl.setAttribute('stroke-opacity', '0.45');
            hatch.appendChild(hl);
            d.appendChild(hatch);
            overlay.appendChild(d);
        }

        /** Bands for a container's title / footer, stack margins and border, gaps between children, and what resizeParent / resizeLast did. */
        function drawContainer(c, cs, s, before, edited) {
            var st = scratch.view.getState(c);
            if (!st) return;
            var keysOf = function (list) { return edited ? list : []; };

            var start = typeof scratch.getActualStartSize === 'function' ? scratch.getActualStartSize(c, true) : null;
            if (start && (start.x || start.y || start.width || start.height)) {
                var sides = [
                    [st.x, st.y, st.width, start.y * s], [st.x, st.y, start.x * s, st.height],
                    [st.x + st.width - start.width * s, st.y, start.width * s, st.height], [st.x, st.y + st.height - start.height * s, st.width, start.height * s]
                ];
                var size = Math.max(start.x, start.y, start.width, start.height);
                sides.forEach(function (r) {
                    if (r[2] > 0.5 && r[3] > 0.5) {
                        box(r[0], r[1], r[2], r[3], SE_COLORS.title, { fill: 'url(#se-hatch)', fillOpacity: 1, stroke: false }, keysOf(['startSize', 'horizontal']),
                            'Title band: startSize ' + size + ' (the children are laid out beside it)');
                        label(r[0] + r[2] / 2, r[1] + Math.min(r[3], 14) / 2 + 1, 'startSize ' + size, SE_COLORS.title, keysOf(['startSize', 'horizontal']));
                    }
                });
            }

            var layout = cs.childLayout;
            var kids = [];
            for (var i = 0; i < scratch.getModel().getChildCount(c); i++) {
                var k = scratch.getModel().getChildAt(c, i);
                if (scratch.getModel().isVertex(k) && scratch.view.getState(k)) kids.push(k);
            }

            kids.forEach(function (k) {
                if (k.siloExample) {
                    var ks = scratch.view.getState(k);
                    label(ks.x + ks.width / 2, ks.y + 8, 'example', SE_COLORS.example, keysOf(['childLayout']));
                }
            });

            if (layout === 'stackLayout') {
                var horizontal = flag(cs, 'horizontalStack', true);
                var border = num(cs, 'stackBorder', 0);
                var m = { top: num(cs, 'marginTop', 0), right: num(cs, 'marginRight', 0), bottom: num(cs, 'marginBottom', 0), left: num(cs, 'marginLeft', 0) };
                var head = start || { x: 0, y: 0, width: 0, height: 0 };
                var inner = {
                    x: st.x + (head.x + border) * s, y: st.y + (head.y + border) * s,
                    r: st.x + st.width - (head.width + border) * s, b: st.y + st.height - (head.height + border) * s
                };

                if (border > 0) {
                    box(st.x + head.x * s, st.y + head.y * s, st.width - (head.x + head.width) * s, st.height - (head.y + head.height) * s,
                        SE_COLORS.border, { dash: '2 2' }, keysOf(['stackBorder']), 'stackBorder ' + border);
                    label(st.x + head.x * s + 2, st.y + head.y * s + 6, 'stackBorder ' + border, SE_COLORS.border, keysOf(['stackBorder']), 'start');
                }

                [['marginTop', inner.x, inner.y, inner.r - inner.x, m.top * s], ['marginBottom', inner.x, inner.b - m.bottom * s, inner.r - inner.x, m.bottom * s],
                 ['marginLeft', inner.x, inner.y, m.left * s, inner.b - inner.y], ['marginRight', inner.r - m.right * s, inner.y, m.right * s, inner.b - inner.y]]
                    .forEach(function (band) {
                        if (band[3] <= 0.5 || band[4] <= 0.5) return;
                        box(band[1], band[2], band[3], band[4], SE_COLORS.margin, { fill: SE_COLORS.margin, stroke: false }, keysOf([band[0]]), band[0] + ' ' + m[band[0].substring(6).toLowerCase()]);
                        label(band[1] + band[3] / 2, band[2] + band[4] / 2, band[0] + ' ' + m[band[0].substring(6).toLowerCase()], SE_COLORS.margin, keysOf([band[0]]));
                    });

                // the gaps between children, and the dimension the layout fills
                for (var g = 0; g + 1 < kids.length; g++) {
                    var a = scratch.view.getState(kids[g]), b = scratch.view.getState(kids[g + 1]);
                    var gap = horizontal ? b.x - (a.x + a.width) : b.y - (a.y + a.height);
                    if (gap > 1) {
                        if (horizontal) {
                            line(a.x + a.width, a.y + a.height / 2, b.x, a.y + a.height / 2, SE_COLORS.gap, keysOf(['stackSpacing', 'allowGaps']), '', true);
                            label((a.x + a.width + b.x) / 2, a.y + a.height / 2 - 8, String(Math.round(gap / s)), SE_COLORS.gap, keysOf(['stackSpacing']));
                        } else {
                            line(a.x + a.width / 2, a.y + a.height, a.x + a.width / 2, b.y, SE_COLORS.gap, keysOf(['stackSpacing', 'allowGaps']), '', true);
                            label(a.x + a.width / 2 + 14, (a.y + a.height + b.y) / 2, String(Math.round(gap / s)), SE_COLORS.gap, keysOf(['stackSpacing']));
                        }
                    }
                }

                if (kids.length) {
                    var first = scratch.view.getState(kids[0]);
                    if (horizontal)
                        line(first.x + 6, first.y + 2, first.x + 6, first.y + first.height - 2, SE_COLORS.gap, keysOf(['horizontalStack']), '3 2', true);
                    else
                        line(first.x + 2, first.y + 6, first.x + first.width - 2, first.y + 6, SE_COLORS.gap, keysOf(['horizontalStack']), '3 2', true);

                    var resizeParent = flag(cs, 'resizeParent', true);
                    if (!resizeParent && flag(cs, 'resizeLast', false)) {
                        var last = scratch.view.getState(kids[kids.length - 1]);
                        box(last.x, last.y, last.width, last.height, SE_COLORS.gap, { fill: 'url(#se-hatch)', fillOpacity: 1, width: 2 }, keysOf(['resizeLast']),
                            'resizeLast: the last child fills the rest of the container');
                        label(last.x + last.width / 2, last.y + last.height / 2, 'resizeLast', SE_COLORS.gap, keysOf(['resizeLast']));
                    }
                }
            } else if (layout === 'treeLayout' || layout === 'flowLayout') {
                var pad = num(cs, 'parentPadding', 20);
                box(st.x + pad * s, st.y + pad * s, st.width - 2 * pad * s, st.height - 2 * pad * s, SE_COLORS.margin, { dash: '3 3' }, keysOf(['parentPadding']), 'parentPadding ' + pad);
                label(st.x + pad * s + 2, st.y + pad * s - 6, 'parentPadding ' + pad, SE_COLORS.margin, keysOf(['parentPadding']), 'start');
            }

            // what the layout did to the container itself
            if (before && layout) {
                var bw = Math.round(before.width), bh = Math.round(before.height);
                var aw = Math.round(st.width / s), ah = Math.round(st.height / s);
                if (bw !== aw || bh !== ah) {
                    var keys = keysOf(['resizeParent', 'resizeParentMax', 'childLayout']);
                    var change = [bw !== aw ? 'width ' + bw + ' → ' + aw : '', bh !== ah ? 'height ' + bh + ' → ' + ah : ''].filter(Boolean).join(', ');
                    label(st.x + st.width / 2, st.y + st.height + 9, change, SE_COLORS.gap, keys);
                }
            }
        }

        function drawLabel(st, cs, s) {
            var text = st.text;
            if (!text || !text.bounds || flag(cs, 'noLabel', false)) return null;
            // text.bounds is anchored by the alignment: its corner is at bounds + margin * size (margin -0.5 centers it)
            var m = text.margin || { x: 0, y: 0 };
            var lb = new window.mxRectangle(text.bounds.x + m.x * text.bounds.width, text.bounds.y + m.y * text.bounds.height, text.bounds.width, text.bounds.height);
            var keys = SE_SPACING_KEYS.concat(['labelPosition', 'verticalLabelPosition', 'labelWidth', 'overflow', 'blockSpacing']);
            var inside = !isEdge && lb.x >= st.x - 0.5 && lb.y >= st.y - 0.5 && lb.x + lb.width <= st.x + st.width + 0.5 && lb.y + lb.height <= st.y + st.height + 0.5;

            if (inside && !isEdge) {
                [['spacingTop', st.x, st.y, st.width, lb.y - st.y, text.spacingTop], ['spacingBottom', st.x, lb.y + lb.height, st.width, st.y + st.height - lb.y - lb.height, text.spacingBottom],
                 ['spacingLeft', st.x, lb.y, lb.x - st.x, lb.height, text.spacingLeft], ['spacingRight', lb.x + lb.width, lb.y, st.x + st.width - lb.x - lb.width, lb.height, text.spacingRight]]
                    .forEach(function (band) {
                        if (band[3] <= 0.3 || band[4] <= 0.3) return;
                        box(band[1], band[2], band[3], band[4], SE_COLORS.spacing, { fill: SE_COLORS.spacing, stroke: false, fillOpacity: 0.22 }, [band[0], 'spacing'],
                            band[0] + ': ' + band[5] + ' (spacing + ' + band[0] + ')');
                    });
            }

            if (lb.width > 0.5 && lb.height > 0.5) box(lb.x, lb.y, lb.width, lb.height, SE_COLORS.label, { dash: '4 2' }, keys,
                'Label box ' + Math.round(lb.width / s) + ' × ' + Math.round(lb.height / s) + ': the text is aligned in it');

            var bb = text.boundingBox;
            if (bb && bb.width > 0 && bb.height > 0)
                box(bb.x, bb.y, bb.width, bb.height, SE_COLORS.text, {}, ['align', 'verticalAlign', 'whiteSpace', 'html', 'fontSize', 'fontFamily', 'labelPadding', 'fontStyle'],
                    'The text: ' + Math.round(bb.width / s) + ' × ' + Math.round(bb.height / s));
            return { inside: inside, bounds: lb, text: bb };
        }

        var before = null;   // absolute bounds of the copied cells as they are in the diagram, by original id
        var lastOwn = null;

        function update(tokens) {
            // a token still being typed (key=) is left out, so the preview does not jump
            tokens = tokens.filter(function (t) { return t.named || t.value !== ''; });
            var edited = tokensToStyle(tokens);
            var style = serializeTokens(tokens);

            // the tokens that changed since the last update (first update: nothing pulses)
            changedKeys = {};
            if (lastOwn) {
                var k;
                for (k in edited.own) if (lastOwn.own[k] !== edited.own[k]) changedKeys[k] = true;
                for (k in lastOwn.own) if (!(k in edited.own)) changedKeys[k] = true;
                if (edited.named.join(';') !== lastOwn.named.join(';')) changedKeys['*'] = true;
                if (Object.keys(changedKeys).length) changedKeys['*'] = true;
            }
            lastOwn = edited;

            // first without examples, to see whether the layout has children of its own
            var built = build(style, false);
            var target = built.target;
            var sm = scratch.getModel();
            var cs = scratch.getCellStyle(target) || {};
            var realKids = 0;
            for (var i = 0; i < sm.getChildCount(target); i++) if (sm.isVertex(sm.getChildAt(target, i))) realKids++;
            var examples = !isEdge && !!cs.childLayout && realKids === 0;
            if (examples) {
                built = build(style, true);
                target = built.target;
                cs = scratch.getCellStyle(target) || {};
            }

            if (!before) {
                before = {};
                built.pairs.forEach(function (p) { before[p.orig.id] = absBounds(p.orig); });
            }

            // autosize: the size draw.io would give the cell
            var preferred = null;
            if (!isEdge && flag(cs, 'autosize', false) && typeof scratch.getPreferredSizeForCell === 'function')
                preferred = scratch.getPreferredSizeForCell(target);

            // fit everything (the copies, the cells as they are now, the autosize outline) into the area
            scratch.view.scaleAndTranslate(1, 0, 0);
            var bounds = scratch.getGraphBounds();
            bounds = bounds ? bounds.clone() : new window.mxRectangle(0, 0, 1, 1);
            built.pairs.forEach(function (p) { if (before[p.orig.id] && model.isVertex(p.orig)) bounds.add(before[p.orig.id]); });
            var ts = scratch.view.getState(target);
            if (preferred && ts) bounds.add(new window.mxRectangle(ts.x, ts.y, preferred.width, preferred.height));
            var ps = num(cs, 'perimeterSpacing', 0);
            bounds.grow(Math.max(14, ps + 6));

            var W = Math.max(40, host.clientWidth), H = Math.max(40, host.clientHeight - 14);
            var s = Math.min(2, W / Math.max(1, bounds.width), H / Math.max(1, bounds.height));
            scratch.view.scaleAndTranslate(s, (W / s - bounds.width) / 2 - bounds.x, (H / s - bounds.height) / 2 - bounds.y);
            var t = scratch.view.translate;

            while (overlay.firstChild) overlay.removeChild(overlay.firstChild);
            defs();
            var st = scratch.view.getState(target);
            if (!st) return { notes: [], box: null };

            // the cells as they are now, where Apply would move or resize them
            var moved = [];
            built.pairs.forEach(function (p) {
                var was = before[p.orig.id], now = scratch.view.getState(p.copy);
                if (!was || !now || !model.isVertex(p.orig)) return;
                var nx = now.x / s - t.x, ny = now.y / s - t.y, nw = now.width / s, nh = now.height / s;
                if (Math.abs(was.x - nx) > 0.5 || Math.abs(was.y - ny) > 0.5 || Math.abs(was.width - nw) > 0.5 || Math.abs(was.height - nh) > 0.5) {
                    moved.push({ cell: p.orig, was: was, now: { x: nx, y: ny, width: nw, height: nh } });
                    box((was.x + t.x) * s, (was.y + t.y) * s, was.width * s, was.height * s, SE_COLORS.before, { dash: '5 3' }, ['*'],
                        'Now: ' + Math.round(was.width) + ' × ' + Math.round(was.height) + ' (the solid shape is after Apply)');
                }
            });

            // the containers: the parent (its own style) and the cell (the edited one)
            if (!isEdge && parentIsVertex) {
                var pc = built.root;
                drawContainer(pc, scratch.getCellStyle(pc) || {}, s, before[parent.id], false);
            }
            if (!isEdge) drawContainer(target, cs, s, before[cell.id], true);

            // perimeter spacing
            if (!isEdge && ps > 0) {
                box(st.x - ps * s, st.y - ps * s, st.width + 2 * ps * s, st.height + 2 * ps * s, SE_COLORS.perimeter, { dash: '3 3', rx: 3 }, ['perimeterSpacing'],
                    'perimeterSpacing ' + ps + ': connectors end on this line');
                label(st.x + st.width / 2, st.y - ps * s - 6, 'perimeterSpacing ' + ps, SE_COLORS.perimeter, ['perimeterSpacing']);
            }

            if (isEdge && st.absolutePoints && st.absolutePoints.length > 1) {
                var pts = st.absolutePoints;
                [[true, 'sourcePerimeterSpacing', pts[0]], [false, 'targetPerimeterSpacing', pts[pts.length - 1]]].forEach(function (end) {
                    var term = st.getVisibleTerminalState ? st.getVisibleTerminalState(end[0]) : null;
                    var gap = num(cs, end[1], 0) + (term ? num(term.style, 'perimeterSpacing', 0) : 0);
                    if (gap > 0 && end[2]) {
                        el('circle', { cx: end[2].x, cy: end[2].y, r: Math.max(2, gap * s), fill: 'none', stroke: SE_COLORS.perimeter, 'stroke-dasharray': '2 2' },
                            [end[1], 'perimeterSpacing'], end[1] + ' + the terminal\'s perimeterSpacing: ' + gap);
                        label(end[2].x, end[2].y - gap * s - 7, String(gap), SE_COLORS.perimeter, [end[1]]);
                    }
                });
            }

            var lab = drawLabel(st, cs, s);

            // autosize: the size the cell gets the next time it is autosized
            if (preferred) {
                box(st.x, st.y, preferred.width * s, preferred.height * s, SE_COLORS.autosize, { dash: '6 3', width: 1.6 }, ['autosize'].concat(SE_SPACING_KEYS),
                    'autosize: ' + Math.round(preferred.width) + ' × ' + Math.round(preferred.height));
                label(st.x + preferred.width * s - 2, st.y + preferred.height * s + 8, 'autosize ' + Math.round(preferred.width) + ' × ' + Math.round(preferred.height),
                    SE_COLORS.autosize, ['autosize'], 'end');
            }

            // relative geometry: a fraction of the parent plus an offset
            var geo = model.getGeometry(cell);
            if (!isEdge && geo && geo.relative && parentIsVertex) {
                var pst = scratch.view.getState(built.root);
                if (pst) {
                    var fx = pst.x + geo.x * pst.width, fy = pst.y + geo.y * pst.height;
                    line(fx, pst.y, fx, pst.y + pst.height, SE_COLORS.relative, ['relative'], '1 3');
                    line(pst.x, fy, pst.x + pst.width, fy, SE_COLORS.relative, ['relative'], '1 3');
                    el('circle', { cx: fx, cy: fy, r: 3, fill: SE_COLORS.relative }, ['relative']);
                    var off = geo.offset || { x: 0, y: 0 };
                    if (off.x || off.y) line(fx, fy, fx + off.x * s, fy + off.y * s, SE_COLORS.relative, ['relative'], '', true);
                    label(fx + 4, fy - 8, 'x ' + geo.x + ', y ' + geo.y + ' of parent', SE_COLORS.relative, ['relative'], 'start');
                }
            }

            // the legend: only what is drawn
            var shown = [['before', 'now (before Apply)', moved.length > 0], ['label', 'label box', !!(lab && lab.bounds.width > 0.5)], ['text', 'text', !!(lab && lab.text)],
                ['spacing', 'spacing', !!(lab && lab.inside)], ['autosize', 'autosize', !!preferred], ['perimeter', 'perimeter', ps > 0]];
            legend.innerHTML = '';
            shown.forEach(function (entry) {
                if (!entry[2]) return;
                var span = document.createElement('span');
                span.innerHTML = '<i style="border-color:' + SE_COLORS[entry[0]] + '"></i>' + entry[1];
                legend.appendChild(span);
            });

            var text = st.text;
            var boxModel = {
                edge: isEdge,
                perimeter: ps,
                stroke: num(cs, 'strokeWidth', 1),
                width: Math.round(st.width / s), height: Math.round(st.height / s),
                spacing: text ? { top: text.spacingTop, right: text.spacingRight, bottom: text.spacingBottom, left: text.spacingLeft, base: text.spacing } : null,
                labelBox: lab && lab.bounds.width > 0.5 ? { width: Math.round(lab.bounds.width / s), height: Math.round(lab.bounds.height / s), inside: lab.inside } : null,
                text: lab && lab.text ? { width: Math.round(lab.text.width / s), height: Math.round(lab.text.height / s) } : null,
                labelPadding: cs.labelPadding !== undefined ? String(cs.labelPadding) : '0'
            };

            return {
                notes: styleNotes(edited, cs, {
                    graph: scratch, target: target, cell: cell, isEdge: isEdge, kids: realKids, examples: examples, moved: moved, preferred: preferred,
                    base: graph.getStylesheet().getCellStyle(edited.named.join(';'),
                        isEdge ? graph.getStylesheet().getDefaultEdgeStyle() : graph.getStylesheet().getDefaultVertexStyle()) || {},
                    relative: !isEdge && geo && geo.relative && parentIsVertex ? geo : null,
                    parentStyle: parentIsVertex ? graph.getCellStyle(parent) : null,
                    hasLabel: !!(text && st.text && graph.getLabel(cell)), cellCount: 1
                }),
                box: boxModel,
                changed: changedKeys
            };
        }

        return {
            update: update,
            destroy: function () {
                try { scratch.destroy(); } catch (e) { /* the dialog is going anyway */ }
                if (host.parentNode) host.parentNode.removeChild(host);
                if (overlay.parentNode) overlay.parentNode.removeChild(overlay);
                if (legend.parentNode) legend.parentNode.removeChild(legend);
            }
        };
    }

    /**
     * What the style does that is not visible in it: [{ level: noop | warning | behavior | info | change, keys: [], text }].
     * own is what the editor holds, cs the cell's whole resolved style (named styles, defaults, the edit).
     */
    function styleNotes(edited, cs, ctx) {
        var own = edited.own, notes = [];
        function note(level, keys, text) { notes.push({ level: level, keys: keys, text: text }); }
        function has(k) { return Object.prototype.hasOwnProperty.call(own, k); }

        var layout = cs.childLayout;
        var stack = layout === 'stackLayout';

        // layout tokens that nothing reads here
        var stackOnly = SE_STACK_KEYS.filter(has);
        if (!stack && stackOnly.length)
            note('noop', stackOnly, 'Only stackLayout reads ' + stackOnly.join(', ') + (layout ? ' (childLayout is ' + layout + ')' : ' (no childLayout)') + ': no effect.');
        if (has('resizeParent') && !layout) note('noop', ['resizeParent'], 'resizeParent is read by layouts only (no childLayout): no effect.');
        if (has('parentPadding') && layout !== 'treeLayout' && layout !== 'flowLayout') note('noop', ['parentPadding'], 'Only treeLayout and flowLayout read parentPadding: no effect.');

        if (stack) {
            var horizontal = flag(cs, 'horizontalStack', true);
            var resizeParent = flag(cs, 'resizeParent', true);
            note('info', ['childLayout', 'horizontalStack'], 'Children are lined up ' + (horizontal ? 'left to right' : 'top to bottom') + ' and stretched to the container\'s ' +
                (horizontal ? 'height' : 'width') + ' (less title, margins and stackBorder): their own ' + (horizontal ? 'heights' : 'widths') + ' are replaced.');
            if (resizeParent)
                note('info', ['resizeParent', 'resizeParentMax'], flag(cs, 'resizeParentMax', true)
                    ? 'The container grows to fit its children but never shrinks (resizeParentMax=1).'
                    : 'The container grows or shrinks to fit its children exactly (resizeParentMax=0).');
            if (flag(cs, 'resizeLast', false) && resizeParent)
                note('warning', ['resizeLast', 'resizeParent'], 'resizeLast does nothing while resizeParent is on (it is unless resizeParent=0): the container fits the children instead of the last child filling the container.');
            if (has('resizeParentMax') && !resizeParent) note('noop', ['resizeParentMax'], 'resizeParentMax only counts while resizeParent is on: no effect.');
            if (flag(cs, 'allowGaps', false)) note('info', ['allowGaps', 'stackUnitSize'], 'Gaps you leave between children are kept, in steps of ' + num(cs, 'stackUnitSize', 20) + '.');
            if (has('stackUnitSize') && !flag(cs, 'allowGaps', false)) note('noop', ['stackUnitSize'], 'stackUnitSize only counts with allowGaps=1: no effect.');
        }

        if (layout && SE_LAYOUTS.indexOf(layout) < 0 && !/^[\[%]/.test(layout)) note('warning', ['childLayout'], '\'' + layout + '\' is not a layout draw.io knows: no effect.');
        if (layout && ctx.examples) note('info', ['childLayout'], 'No children yet: the preview lays out three examples.');
        if (layout && !ctx.isEdge && cs.container !== '1' && !(ctx.graph.isSwimlane && ctx.graph.isSwimlane(ctx.target)) && !(ctx.graph.isTable && ctx.graph.isTable(ctx.target)))
            note('warning', ['container', 'childLayout'], 'container=1 is not set: shapes can\'t be dropped into it, so only children added otherwise are laid out.');

        // a parent's layout overrides this cell's position and size
        var ps = ctx.parentStyle;
        if (ps && ps.childLayout === 'stackLayout')
            note('info', [], 'Its parent\'s stackLayout places it and sets its ' + (flag(ps, 'horizontalStack', true) ? 'height' : 'width') + ': x, y and that size are overridden.');
        else if (ps && ps.childLayout) note('info', [], 'Its parent\'s ' + ps.childLayout + ' places it: its position is overridden.');

        // label
        var html = flag(cs, 'html', false);
        if (cs.whiteSpace === 'wrap' && !html) note('warning', ['whiteSpace', 'html'], 'Word wrap needs html=1: this label does not wrap.');
        if (has('overflow') && !html) note('noop', ['overflow'], 'overflow only applies to HTML labels (html=1): no effect.');
        if (html && /^(fill|width)$/.test(cs.overflow || '')) note('info', ['overflow', 'spacing'], 'With overflow=' + cs.overflow + ' the label box is not made smaller by spacing.');
        if (html && cs.overflow === 'block' && !flag(cs, 'blockSpacing', false)) note('info', ['overflow', 'blockSpacing'], 'With overflow=block, spacing is ignored unless blockSpacing=1.');
        if (has('blockSpacing') && cs.overflow !== 'block') note('noop', ['blockSpacing'], 'blockSpacing only counts with overflow=block: no effect.');
        var spacingSet = SE_SPACING_KEYS.filter(has);
        if (spacingSet.length && !ctx.hasLabel) note('noop', spacingSet, 'The cell has no label: spacing moves nothing (it still counts for autosize).');
        if ((cs.labelPosition && cs.labelPosition !== 'center') && (has('spacingLeft') || has('spacingRight') || has('spacing')))
            note('info', ['labelPosition', 'spacingLeft', 'spacingRight'], 'The label box is beside the shape, as wide as the shape: left / right spacing shifts it, without making it narrower.');
        if (has('labelWidth') && (has('spacingLeft') || has('spacingRight'))) note('info', ['labelWidth', 'spacingLeft', 'spacingRight'], 'With labelWidth, left / right spacing shifts the label box, without making it narrower.');
        if (has('labelPadding') && !cs.labelBackgroundColor && !cs.labelBorderColor && !/^(fill|width|block)$/.test(cs.overflow || ''))
            note('noop', ['labelPadding'], 'labelPadding only shows around a label background or border (labelBackgroundColor / labelBorderColor): no visible effect.');
        if (has('fontStyle') && isNumber(own.fontStyle)) {
            var fs = parseInt(own.fontStyle, 10), parts = [];
            if (fs & 1) parts.push('bold');
            if (fs & 2) parts.push('italic');
            if (fs & 4) parts.push('underline');
            if (fs & 8) parts.push('strikethrough');
            note('info', ['fontStyle'], 'fontStyle=' + fs + ': ' + (parts.length ? parts.join(' + ') : 'plain') + '.');
        }
        if (flag(cs, 'noLabel', false)) note('behavior', ['noLabel'], 'The label is hidden, but it is still there (search and export find it).');

        // size
        if (flag(cs, 'autosize', false)) {
            note('behavior', ['autosize'], 'autosize applies when the label is edited, when the cell is inserted and with Arrange > Autosize, not on Apply' +
                (ctx.preferred ? ': it would become ' + Math.round(ctx.preferred.width) + ' × ' + Math.round(ctx.preferred.height) + ' (purple outline)' : '') + '.');
            var unsetSides = ['spacingTop', 'spacingRight', 'spacingBottom', 'spacingLeft'].filter(function (k) { return cs[k] === undefined; });
            if (unsetSides.length) note('info', ['autosize'].concat(unsetSides), 'autosize counts unset ' + unsetSides.join(', ') + ' as 2 each (the label uses 0), so it leaves a little extra room.');
            if (ctx.kids > 0) note('info', ['autosize'], 'autosize fits the label only; the children are not taken into account.');
        }

        // behavior that does not show
        var locks = [['movable', 'moved'], ['resizable', 'resized'], ['rotatable', 'rotated'], ['deletable', 'deleted'], ['editable', 'edited (its label)'],
            ['cloneable', 'duplicated'], ['connectable', 'connected to'], ['bendable', 'bent']]
            .filter(function (l) { return own[l[0]] === '0'; });
        if (locks.length) note('behavior', locks.map(function (l) { return l[0]; }), 'Can\'t be ' + locks.map(function (l) { return l[1]; }).join(', ') + '.');
        if (own.locked === '1') note('behavior', ['locked'], 'Locked: clicking does not select it; it can\'t be moved, resized or deleted (Edit > Select still reaches it).');
        if (own.pointerEvents === '0') note('behavior', ['pointerEvents'], 'Clicks on its empty fill go through to what is behind it.');
        if (own.part === '1') note('behavior', ['part'], 'Clicking it selects its parent; it moves only with the parent.');
        if (own.container === '1') note('behavior', ['container'], 'Shapes dropped on it become its children and move with it.');
        if (own.dropTarget === '0') note('behavior', ['dropTarget'], 'Shapes dropped on it are not added to it.');
        if (own.recursiveResize === '0') note('behavior', ['recursiveResize'], 'Resizing it leaves its children\'s sizes alone.');
        if (own.collapsible === '0') note('behavior', ['collapsible'], 'No +/- icon: it can\'t be folded.');
        if (has('perimeterSpacing') && !ctx.isEdge) note('info', ['perimeterSpacing'], 'Connectors stop ' + own.perimeterSpacing + ' outside the outline (orange line).');

        if (ctx.relative)
            note('info', ['relative'], 'Its position is relative: x ' + ctx.relative.x + ' and y ' + ctx.relative.y + ' are fractions of the parent\'s size' +
                (ctx.relative.offset && (ctx.relative.offset.x || ctx.relative.offset.y) ? ', plus an offset of ' + ctx.relative.offset.x + ', ' + ctx.relative.offset.y : '') +
                ', so it moves along when the parent is resized.');

        // tokens that repeat what is in effect without them: the named styles and the default style, else the built-in default
        var builtIn = { resizeParent: '1', resizeParentMax: '1', resizeLast: '0', horizontalStack: '1', allowGaps: '0', stackSpacing: '0', stackBorder: '0',
            marginTop: '0', marginRight: '0', marginBottom: '0', marginLeft: '0', spacingTop: '0', spacingRight: '0', spacingBottom: '0', spacingLeft: '0',
            perimeterSpacing: '0', autosize: '0', recursiveResize: '1', movable: '1', resizable: '1', deletable: '1', editable: '1', html: '0', noLabel: '0' };
        var same = Object.keys(own).filter(function (k) {
            var base = ctx.base[k];
            return base !== undefined && base !== null ? String(base) === own[k] : builtIn[k] === own[k];
        });
        if (same.length) note('noop', same, same.join(', ') + (same.length > 1 ? ' repeat' : ' repeats') + ' what is in effect without ' +
            (same.length > 1 ? 'them (named or default style, or the built-in default)' : 'it (named or default style, or the built-in default)') + ': no effect.');

        // what Apply moves
        ctx.moved.forEach(function (m) {
            var resized = Math.round(m.was.width) !== Math.round(m.now.width) || Math.round(m.was.height) !== Math.round(m.now.height);
            var what = resized ? 'resizes ' + (m.cell === ctx.cell ? 'this cell' : 'cell ' + m.cell.id) + ' from ' + Math.round(m.was.width) + ' × ' +
                Math.round(m.was.height) + ' to ' + Math.round(m.now.width) + ' × ' + Math.round(m.now.height) : 'moves ' + (m.cell === ctx.cell ? 'this cell' : 'cell ' + m.cell.id);
            note('change', [], 'Apply ' + what + ' (dashed: where it is now).');
        });

        return notes;
    }

    // ---- the dialog ----------------------------------------------------------------------------------------------------

    function showStyleEditor(ui) {
        var graph = ui.editor.graph;
        var cells = graph.getEditableCells(graph.getSelectionCells());
        if (!cells || cells.length === 0) return;

        installStyleEditorCss();
        var model = graph.getModel();
        var cell = cells[0];
        var original = model.getStyle(cell) || '';
        var catalog = styleCatalog(graph, cells);
        var colors = menuColors(ui.container || document.body);
        var dark = colors.dark;

        var root = document.createElement('div');
        root.className = 'se-root';
        var vars = dark
            ? { key: '#d38cf5', named: '#4fd1c5', punct: '#9a9a9a', num: '#79b8ff', enum: '#ffab70', json: '#d6d67a', halo: '#1e1e1e' }
            : { key: '#a626a4', named: '#0b7a75', punct: '#8a8a8a', num: '#1c6fd1', enum: '#b5530a', json: '#6b6b00', halo: '#ffffff' };
        for (var v in vars) root.style.setProperty('--se-' + v, vars[v]);

        // header
        var head = document.createElement('div');
        head.className = 'se-head';
        var title = document.createElement('div');
        title.className = 'se-title';
        title.appendChild(icon('#silo', '', 16));
        title.appendChild(document.createTextNode(window.mxResources.get('editStyle') || 'Edit Style'));
        head.appendChild(title);
        var sub = document.createElement('div');
        sub.className = 'se-sub';
        var name = (graph.getLabel(cell) || '').replace(/<[^>]*>/g, ' ').replace(/\s+/g, ' ').trim();
        sub.textContent = (model.isEdge(cell) ? 'Connector' : 'Shape') + (name ? ' "' + name.substring(0, 40) + '"' : ' ' + cell.id) +
            (cells.length > 1 ? ' and ' + (cells.length - 1) + ' more (all get this style)' : '');
        head.appendChild(sub);
        head.appendChild(toolButton('formatImage', 'Format (Shift+Alt+F)', false, function () { format(); }));
        head.appendChild(toolButton('undoImage', 'Back to the style the cell has', false, function () { replaceAll(formatStyleText(original)); }));
        root.appendChild(head);

        var body = document.createElement('div');
        body.className = 'se-body';
        root.appendChild(body);

        // the editor: a transparent textarea over its highlighted copy
        var left = document.createElement('div');
        left.className = 'se-left';
        body.appendChild(left);
        var code = document.createElement('div');
        code.className = 'se-code';
        var pre = document.createElement('pre');
        pre.setAttribute('aria-hidden', 'true');
        var area = document.createElement('textarea');
        area.spellcheck = false;
        area.setAttribute('autocomplete', 'off');
        area.setAttribute('autocapitalize', 'off');
        area.setAttribute('aria-label', 'Style');
        area.style.caretColor = colors.fg;
        code.appendChild(pre);
        code.appendChild(area);
        left.appendChild(code);

        var info = document.createElement('div');
        info.className = 'se-tokeninfo';
        left.appendChild(info);
        var problemsBox = document.createElement('div');
        problemsBox.className = 'se-problems';
        left.appendChild(problemsBox);

        // the preview, its box model and the effects
        var right = document.createElement('div');
        right.className = 'se-right';
        body.appendChild(right);
        var previewArea = document.createElement('div');
        previewArea.className = 'se-preview';
        right.appendChild(previewArea);
        var boxModelBox = document.createElement('div');
        boxModelBox.className = 'se-bm';
        right.appendChild(boxModelBox);
        var effects = document.createElement('div');
        effects.className = 'se-effects';
        right.appendChild(effects);

        // footer
        var foot = document.createElement('div');
        foot.className = 'se-foot';
        var status = document.createElement('div');
        status.className = 'se-status';
        foot.appendChild(status);
        var cancel = window.mxUtils.button(window.mxResources.get('cancel') || 'Cancel', function () { ui.hideDialog(); });
        cancel.className = 'geBtn';
        var applyButton = window.mxUtils.button(window.mxResources.get('apply') || 'Apply', function (e) { apply(e && e.shiftKey); });
        applyButton.className = 'geBtn gePrimaryBtn';
        applyButton.title = 'Ctrl+Enter; Shift+click applies even with errors';
        foot.appendChild(cancel);
        foot.appendChild(applyButton);
        root.appendChild(foot);

        var preview = null;
        var tokens = [], problems = [];
        var popup = null, popupItems = [], popupIndex = 0, popupCtx = null;

        // ---- text, caret and highlighting

        function setSelection(start, end) {
            area.focus();
            area.setSelectionRange(start, end === undefined ? start : end);
        }

        /** Replaces a range the way typing would (it can be undone with Ctrl+Z). */
        function replaceRange(start, end, text, caretAt) {
            area.focus();
            area.setSelectionRange(start, end);
            if (!document.execCommand('insertText', false, text)) {
                area.setRangeText(text, start, end, 'end');
                refresh();
            }
            if (caretAt !== undefined) area.setSelectionRange(caretAt, caretAt);
        }

        function replaceAll(text) { replaceRange(0, area.value.length, text, 0); }

        function format() {
            var caretToken = tokenAt(area.selectionStart);
            var key = caretToken ? caretToken.key : null;
            replaceAll(formatStyleText(area.value));
            if (key) {
                var again = tokens.filter(function (t) { return t.key === key; })[0];
                if (again) setSelection(again.end);
            }
        }

        function tokenAt(pos) {
            for (var i = 0; i < tokens.length; i++) if (pos >= tokens[i].start && pos <= tokens[i].end) return tokens[i];
            return null;
        }

        function ghostText() {
            if (!popup || !popupItems.length || !popupCtx) return '';
            var item = popupItems[popupIndex];
            var caret = area.selectionStart;
            if (caret !== area.selectionEnd || caret !== popupCtx.from + popupCtx.prefix.length) return '';
            // only at the end of the line, where it can't push other text around
            var rest = area.value.substring(caret).split('\n')[0];
            if (/\S/.test(rest.replace(/^;/, ''))) return '';
            if (item.text.indexOf(popupCtx.prefix) !== 0) return '';
            return item.text.substring(popupCtx.prefix.length) + (popupCtx.kind === 'key' && item.kind === 'key' && !popupCtx.hasEq ? '=' : '');
        }

        function paint() {
            pre.innerHTML = highlightStyleText(area.value, tokens, problems, catalog, area.selectionStart, ghostText());
            pre.scrollTop = area.scrollTop;
        }

        var previewTimer = 0;

        function refresh() {
            tokens = parseStyleText(area.value);
            problems = checkStyleText(area.value, tokens, catalog);
            paint();
            showProblems();
            showTokenInfo();
            clearTimeout(previewTimer);
            previewTimer = setTimeout(updatePreview, 140);
        }

        function showProblems() {
            problemsBox.innerHTML = '';
            var counts = { error: 0, warning: 0, info: 0 };
            problems.slice().sort(function (a, b) { return a.start - b.start; }).forEach(function (p) {
                counts[p.level]++;
                var row = document.createElement('div');
                row.className = 'se-problem';
                var dot = document.createElement('span');
                dot.className = 'se-dot ' + p.level;
                dot.textContent = p.level === 'error' ? '×' : p.level === 'warning' ? '!' : 'i';
                row.appendChild(dot);
                row.appendChild(document.createTextNode('Ln ' + lineOf(area.value, p.start) + ': ' + p.text));
                if (p.fix) {
                    var fix = document.createElement('button');
                    fix.type = 'button';
                    fix.className = 'se-fix';
                    fix.textContent = p.fix.label;
                    fix.addEventListener('click', function (e) {
                        e.stopPropagation();
                        replaceRange(p.fix.start, p.fix.end, p.fix.text, p.fix.start + p.fix.text.length);
                    });
                    row.appendChild(fix);
                }
                row.addEventListener('click', function () { setSelection(p.start, p.end); });
                problemsBox.appendChild(row);
            });
            status.textContent = counts.error + counts.warning + counts.info === 0 ? tokens.length + ' tokens, no problems' :
                [counts.error ? counts.error + ' error' + (counts.error > 1 ? 's' : '') : '', counts.warning ? counts.warning + ' warning' + (counts.warning > 1 ? 's' : '') : '',
                    counts.info ? counts.info + ' note' + (counts.info > 1 ? 's' : '') : ''].filter(Boolean).join(', ');
            status.style.color = counts.error ? '#e53935' : '';
        }

        function showTokenInfo() {
            var t = tokenAt(area.selectionStart);
            info.innerHTML = '';
            if (!t) {
                info.textContent = 'Ctrl+Space completes keys and values, Enter / ; start the next token, Shift+Alt+F formats, Ctrl+Enter applies.';
                info.style.opacity = '0.7';
                return;
            }
            info.style.opacity = '';
            var head = document.createElement('code');
            head.textContent = t.key;
            info.appendChild(head);
            if (t.named) {
                var named = catalog.named[t.key];
                info.appendChild(document.createTextNode(named
                    ? ' named style: ' + Object.keys(named).map(function (k) { return k + '=' + named[k]; }).join('; ')
                    : ' (no such named style)'));
                return;
            }
            var known = catalog.keys[t.key];
            if (!known) {
                info.appendChild(document.createTextNode(' unknown key'));
                return;
            }
            var bits = [];
            if (known.label && known.label !== t.key) bits.push(known.label);
            if (known.type) bits.push(known.type);
            if (known.def !== undefined && known.def !== '') bits.push('default ' + known.def);
            info.appendChild(document.createTextNode(' — ' + bits.join(' · ') + (known.doc ? '. ' + known.doc : '')));
            var values = valuesFor(known, catalog);
            if (values.length && values.length <= 24 && known.type !== 'color') {
                var list = document.createElement('div');
                list.style.cssText = 'opacity:.75;font-family:Consolas,monospace;font-size:11px;';
                list.textContent = values.join(' | ');
                info.appendChild(list);
            }
        }

        // ---- the preview, the box model and the effects

        function updatePreview() {
            if (!preview) return;
            var result = guard('styleEditor.preview', function () { return preview.update(tokens); });
            if (!result) {
                effects.textContent = 'The preview is not available for this cell.';
                return;
            }
            showBoxModel(result.box, result.changed || {});
            showEffects(result.notes, result.changed || {});
        }

        /** Jumps to the token for a key, or starts one. */
        function pick(key) {
            var t = tokens.filter(function (x) { return x.key === key && !x.named; }).pop();
            if (t) {
                setSelection(t.valueStart, t.valueEnd);
                return;
            }
            var text = area.value;
            var end = text.replace(/\s+$/, '').length;
            var insert = (end > 0 && text.charAt(end - 1) !== ';' ? ';' : '') + (end > 0 ? '\n' : '') + key + '=';
            replaceRange(end, text.length, insert, end + insert.length);
            openCompletion(true);
        }

        function showBoxModel(bm, changed) {
            boxModelBox.innerHTML = '';
            if (!bm) return;

            function val(text, key, title) {
                var span = document.createElement('span');
                span.className = 'se-val' + (String(text) === '0' || text === '-' ? ' se-zero' : '') + (changed[key] ? ' se-flash' : '');
                span.textContent = text;
                span.title = (title || key) + ' — click to edit';
                span.addEventListener('click', function () { pick(key); });
                return span;
            }

            function band(caption, color, sides, captionKey) {
                var b = document.createElement('div');
                b.className = 'se-band';
                b.style.borderColor = color;
                b.style.background = color.replace(/^#(..)(..)(..)$/, function (m, r, g, bl) {
                    return 'rgba(' + parseInt(r, 16) + ',' + parseInt(g, 16) + ',' + parseInt(bl, 16) + ',0.13)';
                });
                var cap = document.createElement('span');
                cap.className = 'se-cap';
                cap.textContent = caption;
                if (captionKey) {
                    cap.style.cursor = 'pointer';
                    cap.title = captionKey + ' — click to edit';
                    cap.addEventListener('click', function () { pick(captionKey); });
                }
                b.appendChild(cap);
                ['t', 'l', 'r', 'b'].forEach(function (side) {
                    var cellEl = document.createElement('div');
                    cellEl.className = 'se-' + side;
                    if (sides && sides[side]) cellEl.appendChild(sides[side]);
                    else cellEl.innerHTML = '&nbsp;';
                    b.appendChild(cellEl);
                });
                var inner = document.createElement('div');
                inner.className = 'se-in';
                b.appendChild(inner);
                return { band: b, inner: inner };
            }

            var outer = boxModelBox;
            if (!bm.edge) {
                var perim = band('perimeterSpacing', SE_COLORS.perimeter, { t: val(bm.perimeter, 'perimeterSpacing') }, 'perimeterSpacing');
                outer.appendChild(perim.band);
                var stroke = band('strokeWidth', SE_COLORS.border, { t: val(bm.stroke, 'strokeWidth') }, 'strokeWidth');
                perim.inner.appendChild(stroke.band);
                outer = stroke.inner;
            }

            var shapeBand = band((bm.edge ? 'connector' : 'shape') + (bm.edge ? '' : ' ' + bm.width + ' × ' + bm.height), SE_COLORS.before, null);
            outer.appendChild(shapeBand.band);
            if (!bm.spacing) {
                shapeBand.inner.textContent = 'no label';
                return;
            }

            var sp = bm.spacing;
            var spacing = band('spacing ' + sp.base, SE_COLORS.spacing, {
                t: val(sp.top, 'spacingTop', 'spacing + spacingTop'), r: val(sp.right, 'spacingRight', 'spacing + spacingRight'),
                b: val(sp.bottom, 'spacingBottom', 'spacing + spacingBottom'), l: val(sp.left, 'spacingLeft', 'spacing + spacingLeft')
            }, 'spacing');
            shapeBand.inner.appendChild(spacing.band);

            var lbText = bm.labelBox ? 'label box ' + bm.labelBox.width + ' × ' + bm.labelBox.height + (bm.labelBox.inside ? '' : ' (outside)') : 'label box';
            var labelBand = band(lbText, SE_COLORS.label, { t: val(bm.labelPadding, 'labelPadding', 'labelPadding (around the text background)') });
            spacing.inner.appendChild(labelBand.band);
            var content = document.createElement('div');
            content.className = 'se-content';
            content.textContent = bm.text ? 'text ' + bm.text.width + ' × ' + bm.text.height : 'text';
            labelBand.inner.appendChild(content);
        }

        function showEffects(notes, changed) {
            effects.innerHTML = '';
            var order = { change: 0, warning: 1, noop: 2, behavior: 3, info: 4 };
            notes.sort(function (a, b) {
                var ca = a.keys.some(function (k) { return changed[k]; }) ? 0 : 1, cb = b.keys.some(function (k) { return changed[k]; }) ? 0 : 1;
                return ca - cb || order[a.level] - order[b.level];
            });
            if (!notes.length) {
                effects.textContent = 'Nothing here has an effect you can\'t see.';
                effects.style.opacity = '0.7';
                return;
            }
            effects.style.opacity = '';
            notes.forEach(function (n) {
                var row = document.createElement('div');
                row.className = 'se-effect' + (n.keys.some(function (k) { return changed[k]; }) ? ' se-changed se-flash' : '');
                var dot = document.createElement('span');
                dot.className = 'se-dot ' + n.level;
                dot.textContent = { change: '⇄', warning: '!', noop: '∅', behavior: '⚙', info: 'i' }[n.level];
                dot.title = { change: 'What Apply changes', warning: 'Probably not what you want', noop: 'No effect', behavior: 'Behavior (not visible)', info: 'How it works' }[n.level];
                row.appendChild(dot);
                var text = document.createElement('div');
                text.appendChild(document.createTextNode(n.text + ' '));
                n.keys.forEach(function (k) {
                    if (k === 'relative' || k === '*') return;
                    var chip = document.createElement('span');
                    chip.className = 'se-chip';
                    chip.textContent = k;
                    chip.title = 'Go to ' + k;
                    chip.addEventListener('click', function () { pick(k); });
                    text.appendChild(chip);
                    text.appendChild(document.createTextNode(' '));
                });
                row.appendChild(text);
                effects.appendChild(row);
            });
        }

        // ---- completion

        function closeCompletion() {
            if (popup) popup.remove();
            popup = null;
            popupItems = [];
            popupCtx = null;
            paint();
        }

        function openCompletion(explicit) {
            var caret = area.selectionStart;
            if (caret !== area.selectionEnd) return closeCompletion();
            var ctx = completionContext(area.value, caret);
            if (!ctx || (ctx.kind === 'value' && !catalog.keys[ctx.key])) return closeCompletion();
            var items = completionItems(ctx, catalog, tokens, explicit);
            if (!items.length) return closeCompletion();

            var keep = popup && popupItems[popupIndex] ? popupItems[popupIndex].text : null;
            popupCtx = ctx;
            popupItems = items;
            popupIndex = 0;
            if (keep) items.forEach(function (it, i) { if (it.text === keep && it.text.toLowerCase().indexOf(ctx.prefix.toLowerCase()) === 0) popupIndex = i; });

            if (!popup) {
                popup = document.createElement('div');
                popup.className = 'se-popup';
                popup.setAttribute('role', 'listbox');
                popup.style.background = colors.bg;
                popup.style.color = colors.fg;
                for (var v in vars) popup.style.setProperty('--se-' + v, vars[v]);
                popup.addEventListener('mousedown', function (e) { e.preventDefault(); });
                document.body.appendChild(popup);
            }
            renderCompletion();
            paint();
            placeCompletion();
        }

        function renderCompletion() {
            popup.innerHTML = '';
            var prefix = popupCtx.prefix;
            popupItems.forEach(function (item, i) {
                var row = document.createElement('div');
                row.className = 'se-item' + (i === popupIndex ? ' se-sel' : '') + (item.set ? ' se-set' : '');
                row.setAttribute('role', 'option');
                var kind = document.createElement('span');
                kind.className = 'se-kind';
                kind.textContent = item.kind === 'key' ? '◆' : item.kind === 'named' ? '§' : '•';
                kind.style.color = item.kind === 'key' ? 'var(--se-key)' : item.kind === 'named' ? 'var(--se-named)' : 'var(--se-enum)';
                row.appendChild(kind);
                if (popupCtx.key && catalog.keys[popupCtx.key] && catalog.keys[popupCtx.key].type === 'color' && isColor(item.text) && !/^(none|default)$/.test(item.text)) {
                    var swatch = document.createElement('span');
                    swatch.style.cssText = 'width:10px;height:10px;border:1px solid rgba(128,128,128,.6);background:' + item.text + ';';
                    row.appendChild(swatch);
                }
                var name = document.createElement('span');
                var at = prefix ? item.text.toLowerCase().indexOf(prefix.toLowerCase()) : -1;
                if (at >= 0) {
                    name.appendChild(document.createTextNode(item.text.substring(0, at)));
                    var b = document.createElement('b');
                    b.textContent = item.text.substring(at, at + prefix.length);
                    name.appendChild(b);
                    name.appendChild(document.createTextNode(item.text.substring(at + prefix.length)));
                } else name.textContent = item.text;
                row.appendChild(name);
                if (item.detail || item.set) {
                    var d = document.createElement('span');
                    d.className = 'se-d';
                    d.textContent = (item.set ? 'set · ' : '') + (item.detail || '');
                    row.appendChild(d);
                }
                row.addEventListener('click', function () { popupIndex = i; acceptCompletion(); });
                popup.appendChild(row);
            });
            var sel = popup.children[popupIndex];
            if (sel && sel.scrollIntoView) sel.scrollIntoView({ block: 'nearest' });
        }

        function placeCompletion() {
            var marker = pre.querySelector('.se-caret');
            if (!popup || !marker) return;
            var r = marker.getBoundingClientRect();
            var top = r.bottom + 2, leftPos = r.left - 18;
            var h = popup.offsetHeight, w = popup.offsetWidth;
            if (top + h > window.innerHeight - 4) top = Math.max(4, r.top - h - 2);
            popup.style.left = Math.max(4, Math.min(leftPos, window.innerWidth - w - 4)) + 'px';
            popup.style.top = top + 'px';
        }

        function acceptCompletion() {
            var item = popupItems[popupIndex], ctx = popupCtx;
            if (!item || !ctx) return;
            var text = area.value;
            closeCompletion();

            if (ctx.kind === 'key') {
                if (item.kind === 'named') {
                    var hasSemi = text.charAt(ctx.to) === ';';
                    replaceRange(ctx.from, ctx.to, item.text + (hasSemi ? '' : ';'), ctx.from + item.text.length + 1);
                    return;
                }
                if (ctx.hasEq) {
                    var eq = text.indexOf('=', ctx.to);
                    replaceRange(ctx.from, ctx.to, item.text, eq + 1 + (item.text.length - (ctx.to - ctx.from)));
                } else {
                    replaceRange(ctx.from, ctx.to, item.text + '=', ctx.from + item.text.length + 1);
                }
                // straight on to the values, as browsers do for CSS
                openCompletion(true);
                return;
            }

            // a value: end the token if it is not ended yet
            var after = text.substring(ctx.to);
            var ended = /^[ \t]*;/.test(after);
            var atLineEnd = /^[ \t]*(\n|$)/.test(after);
            var insert = item.text + (ended ? '' : ';');
            replaceRange(ctx.from, ctx.to, insert, ctx.from + insert.length + (ended ? after.indexOf(';') + 1 : 0));
            if (!ended && atLineEnd && /^\s*$/.test(area.value.substring(area.selectionStart))) {
                // the last token: open the next line, ready for a key
                replaceRange(area.selectionStart, area.selectionStart, '\n' + currentIndent(ctx.from));
            }
        }

        // ---- typing

        function currentIndent(pos) {
            var lineStart = area.value.lastIndexOf('\n', pos - 1) + 1;
            return /^[ \t]*/.exec(area.value.substring(lineStart))[0];
        }

        /** How deep in [ ] / { } the caret is within its token. */
        function bracketDepth(pos) {
            var s = area.value.lastIndexOf(';', pos - 1) + 1, depth = 0;
            for (var i = s; i < pos; i++) {
                var c = area.value.charAt(i);
                if (c === '[' || c === '{') depth++;
                else if (c === ']' || c === '}') depth--;
            }
            return Math.max(0, depth);
        }

        area.addEventListener('keydown', function (e) {
            var start = area.selectionStart, end = area.selectionEnd, text = area.value;

            if (popup) {
                if (e.key === 'ArrowDown' || e.key === 'ArrowUp' || e.key === 'PageDown' || e.key === 'PageUp') {
                    var step = e.key === 'ArrowDown' ? 1 : e.key === 'ArrowUp' ? -1 : e.key === 'PageDown' ? 8 : -8;
                    popupIndex = Math.max(0, Math.min(popupItems.length - 1, popupIndex + step));
                    renderCompletion();
                    paint();
                    e.preventDefault();
                    return;
                }
                if ((e.key === 'Enter' && !e.ctrlKey) || e.key === 'Tab' || (e.key === 'ArrowRight' && ghostText())) {
                    acceptCompletion();
                    e.preventDefault();
                    return;
                }
                if (e.key === 'Escape') {
                    closeCompletion();
                    e.preventDefault();
                    e.stopPropagation();
                    return;
                }
            }

            if (e.key === ' ' && e.ctrlKey) {
                openCompletion(true);
                e.preventDefault();
                return;
            }
            if (e.key === 'Enter' && (e.ctrlKey || e.metaKey)) {
                apply(e.shiftKey);
                e.preventDefault();
                return;
            }
            if ((e.key === 's' || e.key === 'S') && (e.ctrlKey || e.metaKey)) {
                apply(false);
                e.preventDefault();
                return;
            }
            if ((e.key === 'F' || e.key === 'f') && e.shiftKey && e.altKey) {
                format();
                e.preventDefault();
                return;
            }
            if (e.key === 'Tab') {
                if (e.shiftKey) {
                    var ls = text.lastIndexOf('\n', start - 1) + 1;
                    var lead = /^ {1,4}/.exec(text.substring(ls));
                    if (lead) replaceRange(ls, ls + lead[0].length, '', Math.max(ls, start - lead[0].length));
                } else replaceRange(start, end, SE_INDENT);
                e.preventDefault();
                return;
            }
            if (e.key === 'Enter' && !e.shiftKey && start === end) {
                // keep the indent, one more inside [ ] / { }; the end of a token gets its ';'
                var depth = bracketDepth(start);
                var indent = currentIndent(start);
                var before = text.substring(text.lastIndexOf('\n', start - 1) + 1, start);
                var afterLine = text.substring(start).split('\n')[0];
                var semi = '';
                if (depth === 0 && /=\s*\S/.test(before) && !/;\s*$/.test(before) && !/\S/.test(afterLine) && !/[\[{,]\s*$/.test(before)) semi = ';';
                if (depth > 0 && /[\[{]\s*$/.test(before)) indent += SE_INDENT;
                if (depth === 0 && semi === '' && /^\s*$/.test(before)) indent = '';
                replaceRange(start, end, semi + '\n' + indent);
                e.preventDefault();
                return;
            }
            if (e.key === ';' && start === end && bracketDepth(start) === 0) {
                // like a browser's CSS editor: ';' at the end of a line ends the token and starts the next one
                var rest = text.substring(start).split('\n')[0];
                var lineBefore = text.substring(text.lastIndexOf('\n', start - 1) + 1, start);
                if (!/\S/.test(rest) && /\S/.test(lineBefore)) {
                    replaceRange(start, end, ';\n' + currentIndent(start));
                    e.preventDefault();
                    return;
                }
            }
            if ((e.key === ']' || e.key === '}') && start === end) {
                var ls2 = text.lastIndexOf('\n', start - 1) + 1;
                if (/^[ \t]+$/.test(text.substring(ls2, start)) && text.substring(ls2, start).length >= SE_INDENT.length) {
                    replaceRange(start - SE_INDENT.length, start, e.key);
                    e.preventDefault();
                }
            }
        });

        var lastInput = '';
        area.addEventListener('input', function (e) {
            lastInput = e.inputType || '';
            refresh();
            var typed = e.data || '';
            if (lastInput === 'insertText' && /[\w.\-=#]/.test(typed)) openCompletion(false);
            else if (lastInput === 'deleteContentBackward' && popup) openCompletion(false);
            else if (popup) closeCompletion();
        });
        area.addEventListener('scroll', function () {
            pre.scrollTop = area.scrollTop;
            if (popup) placeCompletion();
        });
        area.addEventListener('click', function () { if (popup) closeCompletion(); showTokenInfo(); paint(); });
        area.addEventListener('keyup', function (e) {
            if (/^(Arrow|Home|End|Page)/.test(e.key) && !popup) { showTokenInfo(); paint(); }
        });
        area.addEventListener('blur', function () { setTimeout(function () { if (document.activeElement !== area) closeCompletion(); }, 120); });

        // ---- apply

        function apply(force) {
            refresh();
            var errors = problems.filter(function (p) { return p.level === 'error'; });
            if (errors.length && !force) {
                status.textContent = 'Fix the ' + (errors.length > 1 ? errors.length + ' errors' : 'error') + ' first (Shift+Apply applies anyway).';
                status.style.color = '#e53935';
                setSelection(errors[0].start, errors[0].end);
                return;
            }

            var style = serializeTokens(tokens);
            ui.hideDialog();
            if (cells.length === 1 && style === serializeTokens(parseStyleText(original))) return;

            // like draw.io's own Edit Style: inside an arrange, so connection points and auto-routing follow the new style
            var arranging = typeof graph.beginArrange === 'function';
            var arrange = arranging ? graph.beginArrange() : null;
            if (!arranging) model.beginUpdate();
            try {
                graph.setCellStyle(style, cells);
            } finally {
                if (arranging) graph.endArrange(arrange);
                else model.endUpdate();
            }
        }

        function close() {
            clearTimeout(previewTimer);
            if (popup) popup.remove();
            popup = null;
            if (resizeObserver) resizeObserver.disconnect();
            if (preview) preview.destroy();
            preview = null;
        }

        // ---- show

        var w = Math.max(760, Math.min(1080, window.innerWidth - 120));
        var h = Math.max(460, Math.min(660, window.innerHeight - 140));
        ui.showDialog(root, w, h, true, true, close, true, null, new window.mxRectangle(0, 0, 760, 460));

        area.value = formatStyleText(original);
        preview = guard('styleEditor.preview', function () { return createStylePreview(ui, cell, previewArea); }) || null;
        if (!preview) previewArea.textContent = 'The preview is not available.';
        refresh();
        updatePreview();
        setSelection(area.value.length);
        paint();

        var resizeObserver = typeof ResizeObserver === 'function' ? new ResizeObserver(function () {
            clearTimeout(previewTimer);
            previewTimer = setTimeout(updatePreview, 80);
        }) : null;
        if (resizeObserver) resizeObserver.observe(previewArea);
    }

    function installStyleEditor(ui) {
        if (options.styleEditor === false) return;
        var action = ui.actions.get('editStyle');
        if (!action) throw new Error('The editStyle action was not found');

        // the key binding (Ctrl+E) and the menus hold on to the action object, so its function is what is replaced
        var stock = action.funct;
        action.funct = function () {
            var done = guard('styleEditor', function () { showStyleEditor(ui); return true; });
            if (!done) stock.apply(this, arguments);
        };
    }

    // ---- the Silo style panels ---------------------------------------------------------------------------------------
    //
    // The Format panel's Style tab, rebuilt as a stack of cards. Each card has a rail on its left with its name (turned);
    // clicking the rail folds the card.
    //   Slots       ten style slots, 1..9 and 0, kept in localStorage. Ctrl+# paints the selection with a slot,
    //               Ctrl+Shift+# stores the selection's style in it, Alt+Shift+# makes it the style of new cells, Ctrl+Alt+#
    //               clears it. Holding the modifiers shows a heads-up display of the slots for that mode. A slot holds a
    //               node, an edge and / or a label style. What Ctrl+Shift+# stores depends on the selection:
    //                 nothing                              the default node style
    //                 one kind (or several styled alike)   that style
    //                 one kind, several styles             the tokens they share (none shared: the default node style)
    //                 several kinds                        a 3-way slot: a style per kind
    //   Swatches    tabs: Fills (Alt+F), Styles (Alt+Y, draw.io's color schemes), Palette (Alt+L), Patterns (Alt+T) and
    //               History (Alt+H, the styles cells were given recently). Alt+1..8 are the quick fills.
    //   Selection   a live preview of the selection; drag the rulers' grips to resize, the arrows nudge it.
    //   Flags, Label, Layout   one-click toggles for the common keys.
    //   draw.io     draw.io's own Style tab, folded, so nothing is lost.
    // The Arrange tab gets the Toolbox (text, lines, transform, layout, view, shapes to drag, the slots as presets).
    //
    // Drag and drop: swatches, colors, history tiles and slots drag onto a cell on the canvas (applied to it, or to the whole
    // selection when dropped on a selected cell; on empty canvas a new node in that style is made), onto a slot (stored),
    // and slots onto each other (swapped) or onto the bin (cleared).
    //
    // draw.io internals used (VERIFY on a version change): StyleFormatPanel / ArrangePanel / DiagramStylePanel
    // .prototype.init (wrapped), panel.listeners (destroyed with the panel), StyleFormatPanel.prototype.defaultColorSchemes,
    // ColorDialog.prototype.presetColors, Editor.fillStyles / roughFillStyles, Editor.isDarkMode, ui.getSelectionState(),
    // ui.dialogs, graph.currentVertexStyle / currentEdgeStyle, graph.getCellAt, graph.toggleCellStyleFlags,
    // graph.toggleCellStyles, graph.turnShapes, graph.moveCells, ui.sidebar.createVertexTemplate, mxCellHighlight,
    // mxStyleChange, and the actions named in the toolbox.

    var SP_VIEW_KEY = 'silo.stylePanel.view';
    var SP_SLOTS_KEY = 'silo.stylePanel.slots';
    var SP_HISTORY_KEY = 'silo.stylePanel.history';
    var SP_COLORS_KEY = 'silo.stylePanel.colors';
    var SP_MIME = 'application/x-silo-style';
    var SP_DIGITS = ['1', '2', '3', '4', '5', '6', '7', '8', '9', '0'];
    var SP_TABS = [
        { id: 'fills', label: 'Fills', key: 'F' }, { id: 'styles', label: 'Styles', key: 'Y' },
        { id: 'palette', label: 'Palette', key: 'L' }, { id: 'patterns', label: 'Patterns', key: 'T' },
        { id: 'history', label: 'History', key: 'H' }
    ];
    var SP_QUICK_FILLS = ['#ffffff', '#eeeeee', '#f9f7ed', '#ffcc99', '#cce5ff', '#ffff88', '#cdeb8b', '#ffcccc'];
    // what a slot's style does not take away from a cell it paints: where its connectors attach, its rotation
    var SP_KEEP = ['entryX', 'entryY', 'entryDx', 'entryDy', 'entryPerimeter', 'exitX', 'exitY', 'exitDx', 'exitDy', 'exitPerimeter', 'rotation'];
    // keys of a swatch that mean nothing on a connector
    var SP_FILL_KEYS = ['fillColor', 'gradientColor', 'gradientDirection', 'fillStyle', 'fillOpacity'];
    var SP_KIND_LETTER = { node: 'N', edge: 'E', label: 'L' };

    var spView = (function () {
        var v = { tab: 'styles', selTab: 'selection', pages: {}, folded: {}, nativeOpen: false, lastFill: null, lastSlot: null };
        var kept = readStored(SP_VIEW_KEY, {});
        for (var k in v) if (kept[k] !== undefined && kept[k] !== null) v[k] = kept[k];
        return v;
    })();
    function spSaveView() { writeStored(SP_VIEW_KEY, spView); }

    var spSlots = (function () {
        var kept = readStored(SP_SLOTS_KEY, null);
        return kept && kept.items ? kept : { items: {}, defaultSlot: null };
    })();
    function spSaveSlots() { writeStored(SP_SLOTS_KEY, spSlots); }

    var spHistory = readStored(SP_HISTORY_KEY, []);
    var spColors = readStored(SP_COLORS_KEY, []);
    var spDrag = null;          // the payload being dragged: { t: 'slot' | 'patch' | 'color' | 'style', ... }
    var spCurrentUi = null;

    var SP_CSS =
        '.sp-root{font:11px Helvetica,Arial,sans-serif;padding:6px 4px 12px;user-select:none;-webkit-user-select:none;white-space:normal;}' +
        '.sp-root *{box-sizing:border-box;}' +
        '.sp-card{display:flex;margin:10px 8px 0;border:1.5px solid rgba(128,128,128,.6);border-radius:8px;overflow:hidden;transition:box-shadow .2s;}' +
        '.sp-card:hover{box-shadow:0 2px 10px rgba(0,0,0,.14);}' +
        '.sp-rail{flex:0 0 24px;display:flex;flex-direction:column;align-items:center;gap:5px;padding:7px 0;background:rgba(128,128,128,.14);' +
            'border-right:1.5px solid rgba(128,128,128,.45);cursor:pointer;transition:background .15s;}' +
        '.sp-rail:hover{background:rgba(63,183,240,.22);}' +
        '.sp-rail.sp-ink-rail{background:#2b2b31;color:#fff;}' +
        '.sp-rail-label{writing-mode:vertical-rl;transform:rotate(180deg);font-weight:bold;font-style:italic;font-size:11px;white-space:nowrap;margin-top:auto;}' +
        '.sp-rail-chip{width:12px;height:12px;border-radius:3px;border:1px solid rgba(0,0,0,.35);flex:0 0 auto;transition:background .3s;}' +
        '.sp-body{flex:1 1 auto;min-width:0;padding:9px 10px 10px;}' +
        '.sp-body.sp-flush{padding:0;}' +
        '.sp-folded-line{opacity:.55;font-style:italic;padding:1px 2px;cursor:pointer;}' +
        '.sp-body.sp-compact{padding:7px 10px;font-size:10.5px;}' +
        '.sp-cchecks{display:grid;grid-template-rows:repeat(5,auto);grid-auto-flow:column;grid-auto-columns:minmax(0,1fr);gap:3px 10px;}' +
        '.sp-indent{padding-left:14px;}' +
        '.sp-compact .sp-slots{grid-template-columns:repeat(10,1fr);gap:3px;}' +
        '.sp-compact .sp-slot{height:20px;}' +
        '.sp-compact .sp-slot-face{width:16px;height:16px;font-size:9px;}' +
        '.sp-compact .sp-peek{display:none;}' +
        '.sp-compact .sp-tools{grid-template-columns:repeat(7,1fr);}' +
        '.sp-sel-line{display:flex;gap:8px;align-items:center;white-space:nowrap;overflow:hidden;}' +
        '.sp-sel-line b{overflow:hidden;text-overflow:ellipsis;}' +
        '.sp-sel-line span{margin-left:auto;opacity:.7;font-variant-numeric:tabular-nums;}' +
        '.sp-ico{display:inline-flex;align-items:center;justify-content:center;line-height:0;pointer-events:none;}' +
        '.sp-tabs{position:relative;display:flex;background:rgba(128,128,128,.12);border-bottom:1.5px solid rgba(128,128,128,.55);}' +
        '.sp-ink{position:absolute;left:0;top:0;bottom:0;width:20%;background:#3fb7f0;box-shadow:inset 0 -3px 0 #1d9bd6;transition:transform .3s cubic-bezier(.3,1.35,.5,1);}' +
        '.sp-tab{position:relative;flex:1 1 0;min-width:0;text-align:center;padding:3px 0 2px;cursor:pointer;line-height:1.15;opacity:.7;transition:opacity .15s,color .2s;}' +
        '.sp-tab:hover{opacity:1;}' +
        '.sp-tab b{display:block;font-size:9.5px;overflow:hidden;text-overflow:ellipsis;}' +
        '.sp-tab small{font-size:9px;opacity:.8;}' +
        '.sp-tab.sp-on{opacity:1;color:#fff;}' +
        '.sp-pane{padding:9px 10px 9px 6px;min-height:58px;}' +
        '@keyframes sp-in{from{opacity:0;transform:translateY(5px);}to{opacity:1;transform:none;}}' +
        '.sp-in{animation:sp-in .22s ease-out;}' +
        '.sp-paged{display:flex;gap:4px;align-items:stretch;}' +
        '.sp-dots{flex:0 0 10px;display:flex;flex-direction:column;align-items:center;justify-content:center;gap:5px;}' +
        '.sp-dot{width:5px;height:5px;border-radius:50%;background:rgba(128,128,128,.55);cursor:pointer;transition:transform .15s,background .15s;}' +
        '.sp-dot:hover{transform:scale(1.6);}' +
        '.sp-dot.sp-on{background:currentColor;transform:scale(1.4);}' +
        '.sp-grid{flex:1 1 auto;display:grid;gap:4px;min-width:0;align-content:start;}' +
        '.sp-tile{position:relative;height:20px;border:1.5px solid rgba(128,128,128,.7);border-radius:3px;display:flex;align-items:center;justify-content:center;' +
            'font-size:10.5px;font-weight:600;cursor:grab;transition:transform .12s,box-shadow .12s;overflow:hidden;}' +
        '.sp-tile:hover{transform:translateY(-2px) scale(1.1);box-shadow:0 3px 8px rgba(0,0,0,.3);z-index:2;}' +
        '.sp-tile svg{position:absolute;left:0;top:0;width:100%;height:100%;}' +
        '.sp-tile b{position:relative;}' +
        '.sp-checker{background-image:linear-gradient(45deg,rgba(128,128,128,.35) 25%,transparent 25%,transparent 75%,rgba(128,128,128,.35) 75%),' +
            'linear-gradient(45deg,rgba(128,128,128,.35) 25%,transparent 25%,transparent 75%,rgba(128,128,128,.35) 75%);background-size:8px 8px;background-position:0 0,4px 4px;}' +
        '.sp-color{height:13px;border-radius:2px;cursor:grab;transition:transform .1s,box-shadow .1s;border:1px solid rgba(0,0,0,.15);position:relative;}' +
        '.sp-color:hover{transform:scale(1.5);box-shadow:0 2px 6px rgba(0,0,0,.4);z-index:2;}' +
        '@keyframes sp-pop{0%{transform:scale(1);}35%{transform:scale(1.3);}100%{transform:scale(1);}}' +
        '.sp-pop{animation:sp-pop .38s cubic-bezier(.3,1.6,.5,1);}' +
        '@keyframes sp-shake{0%,100%{transform:none;}25%{transform:translateX(-3px);}75%{transform:translateX(3px);}}' +
        '.sp-shake{animation:sp-shake .25s ease-in-out 2;}' +
        '.sp-row{display:flex;align-items:center;gap:6px;margin:5px 0;flex-wrap:wrap;}' +
        '.sp-root select.sp-select{position:static;height:22px;font-size:11px;border:1.5px solid rgba(128,128,128,.7);border-radius:5px;padding:0 2px;background:transparent;color:inherit;max-width:100%;width:auto;margin:0;}' +
        '.sp-root select.sp-select option{color:#000;}' +
        '.sp-swatch{position:relative;display:inline-flex;align-items:center;justify-content:center;width:36px;height:22px;border:1.5px solid rgba(128,128,128,.85);' +
            'border-radius:5px;font-weight:bold;font-size:11px;cursor:pointer;overflow:hidden;transition:transform .12s;}' +
        '.sp-swatch:hover{transform:scale(1.08);}' +
        '.sp-swatch input{position:absolute;left:0;top:0;opacity:0;cursor:pointer;width:100%;height:100%;padding:0;margin:0;border:0;}' +
        '.sp-swatch span{color:#000;text-shadow:0 0 2px #fff,0 0 3px #fff;pointer-events:none;}' +
        '.sp-hint{opacity:.65;font-size:10px;margin:6px 0 0;line-height:1.35;}' +
        '.sp-msg{font-weight:bold;font-size:11.5px;margin:1px 0 4px;}' +
        '.sp-btn{display:inline-flex;align-items:center;gap:4px;height:22px;padding:0 6px;border:1.5px solid rgba(128,128,128,.6);border-radius:6px;' +
            'background:rgba(128,128,128,.08);color:inherit;cursor:pointer;font-size:10.5px;transition:background .12s,transform .12s;}' +
        '.sp-btn:hover{background:rgba(63,183,240,.22);}' +
        '.sp-btn:active{transform:scale(.95);}' +
        '.sp-root input.sp-range{position:static;flex:1 1 60px;min-width:50px;margin:0;accent-color:#3fb7f0;}' +
        '.sp-root input.sp-text{position:static;flex:1 1 auto;min-width:0;height:20px;font-size:11px;margin:0;padding:0 4px;text-align:left;' +
            'border:1px solid rgba(128,128,128,.5);border-radius:4px;background:transparent;color:inherit;}' +
        '.sp-addbar{display:flex;align-items:center;gap:4px;margin-top:5px;padding:2px 4px;border-radius:5px;' +
            'background:linear-gradient(90deg,rgba(63,183,240,.2),rgba(122,79,214,.15));font-style:italic;}' +
        '.sp-slotwrap{display:flex;gap:6px;align-items:center;}' +
        '.sp-slots{display:grid;grid-template-columns:repeat(5,1fr);gap:6px;flex:1 1 auto;min-width:0;}' +
        '.sp-slot{position:relative;height:28px;border-radius:7px;display:flex;align-items:center;justify-content:center;cursor:pointer;' +
            'transition:transform .15s,box-shadow .15s,background .15s;background:rgba(128,128,128,.1);}' +
        '.sp-slot:hover{transform:translateY(-2px);box-shadow:0 3px 8px rgba(0,0,0,.25);}' +
        '.sp-slot-face{width:22px;height:22px;border-radius:50%;border:1.8px solid currentColor;display:flex;align-items:center;justify-content:center;' +
            'font-weight:bold;font-size:11px;pointer-events:none;}' +
        '.sp-slot.sp-empty .sp-slot-face{border-style:dashed;opacity:.45;background:transparent!important;}' +
        '.sp-slot.sp-default{box-shadow:0 0 0 2px #e53935;}' +
        '.sp-slot.sp-last{background:rgba(63,183,240,.28);}' +
        '.sp-badges{position:absolute;right:1px;bottom:1px;display:flex;gap:1px;pointer-events:none;}' +
        '.sp-badge{font:bold 7px/9px Arial;width:9px;height:9px;text-align:center;border-radius:2px;background:#7a4fd6;color:#fff;}' +
        '.sp-badge.sp-k-edge{background:#d6455b;}.sp-badge.sp-k-label{background:#c99700;}' +
        '.sp-mode-store .sp-slot.sp-empty{background:repeating-linear-gradient(-45deg,rgba(92,184,92,.35) 0 4px,transparent 4px 8px);}' +
        '.sp-mode-clear .sp-slot.sp-empty{opacity:.3;}' +
        '.sp-mode-clear .sp-slot:not(.sp-empty){box-shadow:inset 0 0 0 1.5px #e53935;}' +
        '.sp-mode-default .sp-slot:not(.sp-empty){box-shadow:inset 0 0 0 1.5px #6c8ebf;}' +
        '.sp-over{outline:2px dashed #7a4fd6!important;outline-offset:1px;transform:scale(1.14)!important;}' +
        '.sp-dragging{opacity:.4;}' +
        '.sp-peek{flex:0 0 56px;height:58px;position:relative;}' +
        '.sp-peek-node{position:absolute;left:12px;top:2px;width:40px;height:18px;border:1.5px solid;border-radius:3px;font:bold 9px/15px Arial;text-align:center;}' +
        '.sp-peek-label{position:absolute;left:0;top:24px;font:italic bold 9px Arial;}' +
        '.sp-peek svg{position:absolute;left:0;top:0;overflow:visible;}' +
        '.sp-bin{display:none;align-items:center;justify-content:center;gap:4px;margin-top:5px;height:24px;border:1.5px dashed #e53935;border-radius:6px;color:#e53935;' +
            'font-weight:bold;transition:background .12s,transform .12s;}' +
        'body.sp-drag-on .sp-bin{display:flex;animation:sp-in .2s ease-out;}' +
        '.sp-bin.sp-over{background:rgba(229,57,53,.18);outline:none!important;}' +
        '.sp-hud{position:fixed;z-index:2147483002;transform:translateX(-50%);padding:7px 10px 9px;border-radius:12px;background:rgba(28,28,34,.94);color:#f2f2f2;' +
            'box-shadow:0 10px 30px rgba(0,0,0,.35);border-top:3px solid #3fb7f0;animation:sp-hud .2s cubic-bezier(.3,1.4,.5,1);width:300px;pointer-events:none;' +
            'font:11px Helvetica,Arial,sans-serif;}' +
        '@keyframes sp-hud{from{opacity:0;transform:translate(-50%,10px) scale(.96);}to{opacity:1;transform:translate(-50%,0);}}' +
        '.sp-hud-title{font-weight:bold;margin-bottom:6px;display:flex;align-items:center;gap:6px;}' +
        '.sp-hud-title i{margin-left:auto;font-weight:normal;opacity:.7;}' +
        '.sp-hud .sp-slot{background:rgba(255,255,255,.08);height:30px;}' +
        '.sp-toast{position:fixed;z-index:2147483003;transform:translateX(-50%);padding:5px 12px;border-radius:14px;font:bold 11px Helvetica,Arial,sans-serif;color:#fff;' +
            'background:rgba(28,28,34,.92);box-shadow:0 6px 18px rgba(0,0,0,.3);animation:sp-hud .2s ease-out;transition:opacity .35s,transform .35s;pointer-events:none;white-space:nowrap;}' +
        '.sp-toast.sp-t-store{background:#2e7d32;}.sp-toast.sp-t-warn{background:#b26a00;}.sp-toast.sp-t-clear{background:#c62828;}.sp-toast.sp-t-default{background:#3d5f99;}' +
        '.sp-toast.sp-out{opacity:0;transform:translate(-50%,-8px);}' +
        '.sp-ghost{position:fixed;left:-1000px;top:-1000px;display:flex;align-items:center;gap:6px;padding:4px 9px 4px 4px;border-radius:14px;background:#1c1c22;color:#fff;' +
            'font:bold 11px Helvetica,Arial,sans-serif;}' +
        '.sp-ghost i{width:20px;height:20px;border-radius:50%;border:2px solid #fff;display:inline-block;}' +
        '.sp-checks{display:grid;grid-template-columns:repeat(3,minmax(0,1fr));gap:4px 8px;}' +
        '.sp-checks.sp-two{grid-template-columns:repeat(2,minmax(0,1fr));}' +
        '.sp-check{display:flex;align-items:center;gap:3px;cursor:pointer;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;}' +
        '.sp-root .sp-check input{position:static;margin:0;width:auto;height:auto;accent-color:#3fb7f0;flex:0 0 auto;}' +
        '.sp-h{font-weight:bold;font-size:11.5px;margin:10px 0 5px;display:flex;align-items:center;gap:6px;}' +
        '.sp-h:first-child{margin-top:0;}' +
        '.sp-h small{margin-left:auto;font-weight:normal;opacity:.55;}' +
        '.sp-flags{display:grid;grid-template-columns:repeat(4,1fr);gap:5px;}' +
        '.sp-flag{display:flex;flex-direction:column;align-items:center;gap:1px;padding:3px 0 2px;border-radius:6px;border:1.5px solid transparent;cursor:pointer;' +
            'font-size:9px;line-height:1.1;text-align:center;transition:background .12s,transform .12s;}' +
        '.sp-flag:hover{background:rgba(128,128,128,.15);}' +
        '.sp-flag:active{transform:scale(.92);}' +
        '.sp-flag.sp-on{border-color:#3fb7f0;background:rgba(63,183,240,.2);}' +
        '.sp-aligns{display:flex;gap:14px;align-items:flex-start;}' +
        '.sp-align{display:grid;grid-template-columns:repeat(3,13px);gap:3px;margin-top:2px;}' +
        '.sp-align i{width:12px;height:12px;border-radius:50%;border:1.5px solid currentColor;opacity:.5;cursor:pointer;transition:transform .12s,opacity .12s;}' +
        '.sp-align i:hover{transform:scale(1.3);opacity:1;}' +
        '.sp-align i.sp-on{background:currentColor;opacity:1;}' +
        '.sp-layout{display:flex;flex-wrap:wrap;gap:10px 14px;align-items:flex-start;}' +
        '.sp-stage{position:relative;flex:0 0 186px;height:156px;}' +
        '.sp-shot{position:absolute;left:16px;top:20px;width:124px;height:106px;border:1.5px solid rgba(100,150,180,.5);border-radius:8px;' +
            'background:rgba(128,128,128,.05);overflow:hidden;transform-origin:left top;}' +
        '.sp-shot>.sp-host{position:absolute;left:0;top:0;right:0;bottom:0;pointer-events:none;z-index:1;}' +
        '.sp-shot>.sp-overlay{position:absolute;left:0;top:0;width:100%;height:100%;pointer-events:none;z-index:2;}' +
        '.sp-nudge{position:absolute;z-index:0;width:22px;height:22px;display:flex;align-items:center;justify-content:center;cursor:pointer;opacity:.2;' +
            'color:#5a8fb0;border-radius:50%;transition:opacity .12s,transform .12s,background .12s;}' +
        '.sp-nudge:hover{opacity:.9;transform:scale(1.2);background:rgba(63,183,240,.2);}' +
        '.sp-ruler{position:absolute;display:flex;align-items:center;font-size:10px;}' +
        '.sp-rmid{position:relative;flex:1 1 auto;display:flex;align-items:center;align-self:stretch;}' +
        '.sp-rmid i{flex:1 1 auto;border-top:1.5px solid;opacity:.7;}' +
        '.sp-rmid span{padding:0 3px;white-space:nowrap;font-variant-numeric:tabular-nums;}' +
        '.sp-ruler.sp-rw{left:-6px;top:130px;width:168px;height:16px;}' +
        '.sp-ruler .sp-num{line-height:12px;height:12px;}' +
        '.sp-rw .sp-num{margin:0 4px;}.sp-rh .sp-num{margin:4px 0;}' +
        '.sp-rw .sp-rmid{border-left:1.5px solid;border-right:1.5px solid;margin:2px 0;}' +
        '.sp-ruler.sp-rh{left:154px;top:0;width:30px;height:146px;flex-direction:column;}' +
        '.sp-rh .sp-rmid{flex-direction:column;border-top:1.5px solid;border-bottom:1.5px solid;margin:0 9px;}' +
        '.sp-rh .sp-rmid i{border-top:0;border-left:1.5px solid;}' +
        '.sp-rh .sp-rmid span{writing-mode:vertical-rl;transform:rotate(180deg);padding:3px 0;}' +
        '.sp-grip{position:absolute;width:11px;height:11px;border-radius:50%;background:#3fb7f0;box-shadow:0 0 0 3px rgba(63,183,240,.3);transition:transform .12s;touch-action:none;}' +
        '.sp-grip:hover,.sp-grip.sp-live{transform:scale(1.4);}' +
        '.sp-rw .sp-grip{right:-6px;top:50%;margin-top:-5.5px;cursor:ew-resize;}' +
        '.sp-rh .sp-grip{bottom:-6px;left:50%;margin-left:-5.5px;cursor:ns-resize;}' +
        '.sp-num{display:inline-block;min-width:14px;padding:0 2px;border-radius:3px;text-align:center;font-variant-numeric:tabular-nums;touch-action:none;' +
            'transition:background .12s,color .12s;}' +
        '.sp-num:hover{background:rgba(63,183,240,.22);}' +
        '.sp-num.sp-live{background:#3fb7f0;color:#fff;}' +
        '.sp-root .sp-num input.sp-text{width:40px;flex:none;height:18px;}' +
        '.sp-info{flex:1 1 150px;min-width:150px;line-height:1.6;}' +
        '.sp-info-title{font-weight:bold;font-size:12.5px;margin-bottom:1px;}' +
        '.sp-line{white-space:nowrap;overflow:hidden;text-overflow:ellipsis;}' +
        '.sp-line .sp-k{display:inline-block;min-width:56px;opacity:.75;}' +
        '.sp-line:first-of-type .sp-k{padding-left:10px;min-width:46px;}' +
        '.sp-sides{display:inline-flex;gap:5px;}' +
        '.sp-side{display:inline-flex;align-items:center;}' +
        '.sp-side i{font-style:normal;font-size:9px;opacity:.8;}' +
        '.sp-dim{opacity:.55;}' +
        '.sp-link{color:#1d9bd6;cursor:pointer;text-decoration:underline dotted;}' +
        '.sp-overlays{grid-template-columns:repeat(4,32px);margin-top:8px;}' +
        '.sp-overlays .sp-tool{height:32px;border-radius:8px;}' +        '.sp-code{font:10.5px/1.4 Consolas,"Cascadia Mono",monospace;white-space:pre-wrap;word-break:break-all;max-height:130px;overflow:auto;padding:4px;border-radius:4px;' +
            'background:rgba(128,128,128,.1);user-select:text;-webkit-user-select:text;}' +
        '.sp-tools{display:grid;grid-template-columns:repeat(7,1fr);gap:5px;}' +
        '.sp-tool{height:26px;border:1.3px solid rgba(128,128,128,.65);border-radius:6px;background:rgba(128,128,128,.07);color:inherit;display:flex;align-items:center;' +
            'justify-content:center;cursor:pointer;padding:0;margin:0;box-shadow:0 1.5px 0 rgba(0,0,0,.18);transition:transform .1s,background .12s,box-shadow .1s;}' +
        '.sp-tool:hover{background:rgba(63,183,240,.2);transform:translateY(-1px);}' +
        '.sp-tool:active{transform:translateY(1px);box-shadow:none;}' +
        '.sp-tool.sp-on{background:rgba(63,183,240,.32);border-color:#3fb7f0;}' +
        '.sp-tool:disabled{opacity:.3;cursor:default;transform:none;}' +
        '.sp-shapes{display:flex;flex-wrap:wrap;gap:5px;}' +
        '.sp-shapes>a{border-radius:6px;border:1.3px solid rgba(128,128,128,.45)!important;transition:transform .12s,box-shadow .12s;}' +
        '.sp-shapes>a:hover{transform:scale(1.12);box-shadow:0 3px 8px rgba(0,0,0,.25);}' +
        '.sp-native-body>div{border-left:0!important;}' +
        // draw.io's own rows, sections or not (Opacity is a bare row), at their own width and centered
        '.sp-native-inner{max-width:264px;margin:0 auto;}' +
        '.sp-native-inner>*{max-width:none!important;margin-left:0!important;margin-right:0!important;}';

    function installStylePanelCss() {
        if (document.getElementById('silo-style-panel-css')) return;
        var tag = document.createElement('style');
        tag.id = 'silo-style-panel-css';
        tag.textContent = SP_CSS;
        document.head.appendChild(tag);
    }

    // icons drawn in one line style (24x24, currentColor, so they follow dark mode): a path, layers of paths, or text
    var SP_ICONS = {
        bold: { text: 'B', bold: true, size: 15 }, italic: 'M19 4h-9M14 20H5M15 4L9 20', underline: 'M6 4v6a6 6 0 0 0 12 0V4M4 21h16',
        strike: 'M16 5H9.5a3.5 3.5 0 0 0-1.5 6.7M14 13a3.5 3.5 0 0 1-1.5 6H6M3 12h18', sup: { text: 'X¹', size: 13 }, sub: { text: 'X₁', size: 13 },
        code: 'M16 18l6-6-6-6M8 6l-6 6 6 6', h1: { text: 'H1' }, h2: { text: 'H2' }, h3: { text: 'H3' }, h4: { text: 'H4' },
        fontDown: { text: 'A−', size: 12 }, fontUp: { text: 'A+', size: 13 },
        alignL: 'M3 6h18M3 12h12M3 18h16', alignC: 'M3 6h18M6 12h12M4 18h16', alignR: 'M3 6h18M9 12h12M5 18h16', justify: 'M3 6h18M3 12h18M3 18h18',
        wrap: 'M3 6h18M3 12h14a3 3 0 0 1 0 6h-4M15 16l-2 2 2 2M3 18h6', clear: ['M4 7V4h16v3M9 20h6M12 4v16', { d: 'M3 3l18 18', w: 2.2 }],
        straight: 'M4 20L20 4', ortho: 'M4 20h8V4h8', curved: 'M4 20C4 8 20 16 20 4', elbowH: 'M3 18h9V6h9', elbowV: 'M6 3v9h12v9', entity: 'M3 6h6v12h6V6h6',
        solid: { d: 'M3 12h18', w: 2.6 }, dashed: { d: 'M3 12h18', w: 2.6, dash: '5 3' }, dotted: { d: 'M3 12h18', w: 2.6, dash: '1 3.5' },
        w1: { d: 'M3 12h18', w: 1 }, w2: { d: 'M3 12h18', w: 2.6 }, w4: { d: 'M3 12h18', w: 5 },
        arrNone: 'M3 12h18', arrEnd: 'M3 12h17M14 6l6 6-6 6', arrBoth: 'M4 12h16M15 6l6 6-6 6M9 6l-6 6 6 6',
        waypoints: ['M4 20l6-8 4 4 6-12', { d: 'M10 12m-1.6 0a1.6 1.6 0 1 0 3.2 0a1.6 1.6 0 1 0-3.2 0M14 16m-1.6 0a1.6 1.6 0 1 0 3.2 0a1.6 1.6 0 1 0-3.2 0', fill: true }],
        group: [{ d: 'M2 2h20v20H2z', dash: '3 2.5' }, 'M6 6h6v6H6zM12 12h6v6h-6z'], ungroup: ['M3 3h8v8H3zM13 13h8v8h-8z', { d: 'M15 3h6v6M3 15v6h6', dash: '2 2' }],
        flipH: ['M12 3v18', { d: 'M9 7L3 12l6 5z' }, { d: 'M15 7l6 5-6 5z', fill: true }], flipV: ['M3 12h18', { d: 'M7 9l5-6 5 6z' }, { d: 'M7 15l5 6 5-6z', fill: true }],
        turn: 'M20 12a8 8 0 1 1-2.3-5.7L20 8.5M20 3v5.5h-5.5', front: [{ d: 'M10 10h11v11H10z', o: 0.6 }, { d: 'M3 3h11v11H3z', fill: true }],
        back: [{ d: 'M10 10h11v11H10z', fill: true, o: 0.75 }, 'M3 3h11v11H3z'], dup: 'M8 8h12v12H8zM4 16V4h12', lock: 'M5 11h14v10H5zM8 11V7a4 4 0 0 1 8 0v4',
        autosize: 'M4 9V4h5M20 9V4h-5M4 15v5h5M20 15v5h-5M9 9h6v6H9z',
        alL: 'M4 3v18M8 6h12v4H8zM8 14h7v4H8z', alC: 'M12 3v18M6 6h12v4H6zM8.5 14h7v4h-7z', alR: 'M20 3v18M4 6h12v4H4zM9 14h7v4H9z',
        alT: 'M3 4h18M6 8h4v12H6zM14 8h4v7h-4z', alM: 'M3 12h18M6 6h4v12H6zM14 8.5h4v7h-4z', alB: 'M3 20h18M6 4h4v12H6zM14 9h4v7h-4z',
        distH: 'M4 3v18M20 3v18M9.5 8h5v8h-5z', distV: 'M3 4h18M3 20h18M8 9.5h8v5H8z',
        zoomIn: 'M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM21 21l-5-5M11 8v6M8 11h6', zoomOut: 'M11 4a7 7 0 1 0 0 14 7 7 0 0 0 0-14zM21 21l-5-5M8 11h6',
        fit: 'M4 9V4h5M15 4h5v5M20 15v5h-5M9 20H4v-5M9 9h6v6H9z', actual: { text: '1:1', size: 10 }, grid: 'M3 3h18v18H3zM3 9h18M3 15h18M9 3v18M15 3v18',
        outline: 'M3 5h18v14H3zM12 10h6v6h-6z', layers: 'M12 3l9 5-9 5-9-5 9-5zM3 13l9 5 9-5', page: 'M6 3h9l4 4v14H6zM14 3v5h5',
        noLine: ['M4 20l3-1 10-10-2-2L5 17z', { d: 'M2 2l20 20', w: 2.2 }], noLabel: ['M5 5h14M12 5v14', { d: 'M2 2l20 20', w: 2.2 }],
        noFill: ['M5 12l7-7 7 7-7 7z', { d: 'M2 2l20 20', w: 2.2 }], rounded: 'M4 20V11a7 7 0 0 1 7-7h9',
        dashBox: { d: 'M4 4h16v16H4z', dash: '3.5 2.5' }, shadow: [{ d: 'M8 8h13v13H8z', fill: true, o: 0.45 }, 'M3 3h13v13H3z'],
        sketch: 'M3 17c3-6 5 4 8-2s5 4 8-2M4 8c2.5-1 5 1 8 0s5-1 8 0', glass: 'M4 4h16v16H4zM4 10c5-3 11-3 16 0',
        spacingBox: ['M4 20V8a4 4 0 0 1 4-4h12', { d: 'M20 8v12H8', dash: '1.5 3' }],
        stackLines: { d: 'M4 6h16M4 12h16M4 18h16', w: 2.8 },
        dice: ['M5 3h14a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z',
            { d: 'M8 8m-1.3 0a1.3 1.3 0 1 0 2.6 0a1.3 1.3 0 1 0-2.6 0M16 8m-1.3 0a1.3 1.3 0 1 0 2.6 0a1.3 1.3 0 1 0-2.6 0M12 12m-1.3 0a1.3 1.3 0 1 0 2.6 0a1.3 1.3 0 1 0-2.6 0' +
                'M8 16m-1.3 0a1.3 1.3 0 1 0 2.6 0a1.3 1.3 0 1 0-2.6 0M16 16m-1.3 0a1.3 1.3 0 1 0 2.6 0a1.3 1.3 0 1 0-2.6 0', fill: true }],
        up: 'M12 19V5M6 11l6-6 6 6', down: 'M12 5v14M6 13l6 6 6-6', left: 'M19 12H5M11 6l-6 6 6 6', right: 'M5 12h14M13 6l6 6-6 6',
        trash: 'M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13', chevD: 'M6 9l6 6 6-6', chevR: 'M9 6l6 6-6 6',
        edit: 'M4 20h4L19 9l-4-4L4 16zM14 6l4 4', copy: 'M8 8h12v12H8zM4 16V4h12', star: 'M12 3l2.7 5.6 6.1.9-4.4 4.3 1 6.1L12 17l-5.4 2.9 1-6.1L3.2 9.5l6.1-.9z',
        bucket: ['M5 12l7-7 7 7-7 7z', { d: 'M19 15c0 2-1.2 3-1.2 4a1.2 1.2 0 0 0 2.4 0c0-1-1.2-2-1.2-4z', fill: true }],
        gradient: [{ d: 'M3 3h18v18H3z' }, { d: 'M3 21L21 3v18z', fill: true }], pattern: 'M3 3h18v18H3zM3 9l6-6M3 15L15 3M3 21L21 3M9 21l12-12M15 21l6-6',
        palette: ['M12 3a9 9 0 1 0 0 18c1.5 0 2-1 2-2s-1-2 0-3 2-1 3-1a4 4 0 0 0 4-4c0-4.5-4-8-9-8z',
            { d: 'M7.5 11m-1.2 0a1.2 1.2 0 1 0 2.4 0a1.2 1.2 0 1 0-2.4 0M10.5 7m-1.2 0a1.2 1.2 0 1 0 2.4 0a1.2 1.2 0 1 0-2.4 0M15 7.5m-1.2 0a1.2 1.2 0 1 0 2.4 0a1.2 1.2 0 1 0-2.4 0', fill: true }]
    };

    function spIcon(name, size) {
        var def = SP_ICONS[name];
        var s = size || 18;
        var svg = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" width="' + s + '" height="' + s + '" fill="none" stroke="currentColor" ' +
            'stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">';
        if (def && def.text)
            svg += '<text x="12" y="' + (12 + (def.size || 12) * 0.36) + '" text-anchor="middle" font-family="Segoe UI,Arial,sans-serif" font-weight="' +
                (def.bold ? 800 : 600) + '" font-size="' + (def.size || 12) + '" fill="currentColor" stroke="none">' + def.text + '</text>';
        else
            [].concat(def || []).forEach(function (layer) {
                if (typeof layer === 'string') layer = { d: layer };
                svg += '<path d="' + layer.d + '"' + (layer.fill ? ' fill="currentColor"' : '') + (layer.dash ? ' stroke-dasharray="' + layer.dash + '"' : '') +
                    (layer.w ? ' stroke-width="' + layer.w + '"' : '') + (layer.o ? ' opacity="' + layer.o + '"' : '') + '/>';
            });
        var span = document.createElement('span');
        span.className = 'sp-ico';
        span.innerHTML = svg + '</svg>';
        return span;
    }

    function spEl(tag, cls, text) {
        var e = document.createElement(tag);
        if (cls) e.className = cls;
        if (text !== undefined && text !== null) e.textContent = text;
        return e;
    }

    function spDark() {
        return !!(window.Editor && typeof window.Editor.isDarkMode === 'function' && guard('stylePanel.dark', function () { return window.Editor.isDarkMode(); }));
    }

    // ---- styles: kinds, common tokens, combining ---------------------------------------------------------------------

    /** node, edge or label (a text cell, or a label on a connector). */
    function spKind(graph, cell) {
        var model = graph.getModel();
        if (model.isEdge(cell)) return 'edge';
        if (model.isEdge(model.getParent(cell))) return 'label';
        var named = parseStyle(model.getStyle(cell)).named;
        return named.indexOf('text') >= 0 || named.indexOf('edgeLabel') >= 0 ? 'label' : 'node';
    }

    function spStyleString(parsed) {
        return parsed.named.map(function (n) { return n + ';'; }).join('') +
            Object.keys(parsed.own).map(function (k) { return k + '=' + parsed.own[k] + ';'; }).join('');
    }

    /** A style object (graph.currentVertexStyle) as a style string. */
    function spObjectStyle(obj) {
        if (!obj) return '';
        return Object.keys(obj).filter(function (k) { return obj[k] !== null && obj[k] !== undefined; })
            .map(function (k) { return k + '=' + obj[k] + ';'; }).join('');
    }

    function spPatchString(keys) {
        return Object.keys(keys).filter(function (k) { return keys[k] !== null && keys[k] !== undefined && keys[k] !== ''; })
            .map(function (k) { return k + '=' + keys[k] + ';'; }).join('');
    }

    /** The style the strings share: all of it when they are alike, else the named styles and key=values they all have. */
    function spCommon(styles) {
        if (!styles.length) return '';
        if (styles.every(function (s) { return s === styles[0]; })) return styles[0];
        var parsed = styles.map(parseStyle), first = parsed[0];
        var named = first.named.filter(function (n) { return parsed.every(function (p) { return p.named.indexOf(n) >= 0; }); });
        var own = {};
        for (var k in first.own)
            if (parsed.every(function (p) { return p.own[k] === first.own[k]; })) own[k] = first.own[k];
        return spStyleString({ named: named, own: own });
    }

    /** A cell's style painted with another: merge lays its keys over the cell's; otherwise it replaces the style but SP_KEEP. */
    function spCombine(cellStyle, style, merge) {
        var cell = parseStyle(cellStyle), next = parseStyle(style);
        if (merge) {
            var own = {}, k;
            for (k in cell.own) own[k] = cell.own[k];
            for (k in next.own) own[k] = next.own[k];
            return spStyleString({ named: next.named.length ? next.named : cell.named, own: own });
        }
        SP_KEEP.forEach(function (key) { if (cell.own[key] !== undefined && next.own[key] === undefined) next.own[key] = cell.own[key]; });
        return spStyleString(next);
    }

    function spResolved(graph, style, kind) {
        var sheet = graph.getStylesheet();
        var base = kind === 'edge' ? sheet.getDefaultEdgeStyle() : sheet.getDefaultVertexStyle();
        return guard('stylePanel.resolve', function () { return sheet.getCellStyle(style || '', base); }) || {};
    }

    function spColor(v, fallback) {
        if (v === undefined || v === null || v === '' || v === 'default') return fallback;
        return v === 'none' ? 'transparent' : v;
    }

    function spHex(v, fallback) {
        return /^#[0-9a-f]{6}$/i.test(String(v || '')) ? v : fallback;
    }

    /** Makes an element look like a style: its fill (or gradient), line, corners and text color; connectors as a line. */
    function spPaint(elm, graph, style, kind) {
        var s = spResolved(graph, style, kind);
        var dark = spDark();
        var ink = dark ? '#e6e6e6' : '#1a1a1a', paper = dark ? '#2a2a2a' : '#ffffff';
        var stroke = spColor(s.strokeColor, ink);
        elm.style.color = spColor(s.fontColor, ink);
        if (kind === 'edge') {
            elm.style.background = 'transparent';
            elm.style.borderColor = 'rgba(128,128,128,.35)';
            var line = document.createElementNS(SVG_NS, 'svg');
            line.setAttribute('viewBox', '0 0 40 20');
            line.setAttribute('preserveAspectRatio', 'none');
            line.innerHTML = '<path d="M4 16 ' + (s.curved == 1 ? 'C 14 16 26 4 36 4' : s.edgeStyle ? 'H 20 V 4 H 36' : 'L 36 4') + '" fill="none" stroke="' + stroke +
                '" stroke-width="' + Math.min(4, parseFloat(s.strokeWidth) || 1.5) + '"' + (s.dashed == 1 ? ' stroke-dasharray="4 3"' : '') + '/>' +
                (s.endArrow !== 'none' ? '<path d="M31 2 L37 4 L33 9 Z" fill="' + stroke + '"/>' : '');
            elm.insertBefore(line, elm.firstChild);
            return;
        }
        var fill = kind === 'label' && (s.fillColor === undefined || s.fillColor === 'none') ? 'transparent' : spColor(s.fillColor, paper);
        var gradient = spColor(s.gradientColor, null);
        var dirs = { south: 'to bottom', north: 'to top', east: 'to right', west: 'to left' };
        elm.style.background = gradient && fill !== 'transparent'
            ? (s.gradientDirection === 'radial' ? 'radial-gradient(' + fill + ',' + gradient + ')' : 'linear-gradient(' + (dirs[s.gradientDirection] || 'to bottom') + ',' + fill + ',' + gradient + ')')
            : fill;
        if (fill === 'transparent' && kind !== 'label') elm.classList.add('sp-checker');
        elm.style.borderColor = kind === 'label' && stroke === ink && !s.strokeColor ? 'rgba(128,128,128,.35)' : stroke;
        elm.style.borderStyle = s.dashed == 1 ? 'dashed' : 'solid';
        elm.style.borderRadius = s.rounded == 1 ? '7px' : s.shape === 'ellipse' || /ellipse/.test(style || '') ? '50%' : '3px';
        if (s.shadow == 1) elm.style.boxShadow = '2px 2px 0 rgba(0,0,0,.3)';
        if (s.opacity !== undefined && s.opacity < 100) elm.style.opacity = Math.max(0.25, s.opacity / 100);
        if (kind === 'label') elm.style.fontStyle = 'italic';
    }

    // ---- applying ---------------------------------------------------------------------------------------------------

    /** Changes the cells' styles in one undoable edit (fn returns the new style, or null to leave the cell); flashes them. */
    function spUpdate(graph, cells, fn) {
        var model = graph.getModel(), changed = [];
        if (!cells.length) return changed;
        model.beginUpdate();
        try {
            cells.forEach(function (c) {
                var style = model.getStyle(c) || '';
                var next = fn(c, style);
                if (next === null || next === undefined || next === style) return;
                model.setStyle(c, next);
                changed.push(c);
            });
        } finally {
            model.endUpdate();
        }
        spFlash(graph, changed);
        return changed;
    }

    function spSetKeys(graph, cells, keys) {
        return spUpdate(graph, cells, function (c, style) {
            var edge = graph.getModel().isEdge(c);
            for (var k in keys) {
                if (edge && SP_FILL_KEYS.indexOf(k) >= 0) continue;
                style = window.mxUtils.setStyle(style, k, keys[k]);
            }
            return style;
        });
    }

    /** A color goes where it makes sense: fill of a node, line of a connector, text of a label (or what `which` says). */
    function spApplyColor(graph, cells, color, which) {
        spView.lastFill = color;
        spSaveView();
        return spUpdate(graph, cells, function (c, style) {
            var kind = spKind(graph, c);
            var key = which === 'stroke' ? 'strokeColor' : which === 'font' ? 'fontColor' : kind === 'edge' ? 'strokeColor' : kind === 'label' ? 'fontColor' : 'fillColor';
            return window.mxUtils.setStyle(style, key, color);
        });
    }

    /** A brief pink outline around cells that just changed. */
    function spFlash(graph, cells) {
        if (!window.mxCellHighlight || !cells || !cells.length) return;
        cells.slice(0, 40).forEach(function (cell) {
            var st = graph.view.getState(cell);
            if (!st) return;
            guard('stylePanel.flash', function () {
                var h = new window.mxCellHighlight(graph, '#ff2d95', 3);
                h.highlight(st);
                var node = h.shape && h.shape.node;
                if (node) {
                    node.style.transition = 'opacity .5s ease-out';
                    setTimeout(function () { node.style.opacity = '0'; }, 40);
                }
                setTimeout(function () { h.destroy(); }, 600);
            });
        });
    }

    function spToast(ui, text, tone) {
        var old = document.querySelector('.sp-toast');
        if (old) old.remove();
        var host = ui.editor.graph.container.getBoundingClientRect();
        var t = spEl('div', 'sp-toast sp-t-' + (tone || 'info'), text);
        t.style.left = (host.left + host.width / 2) + 'px';
        t.style.top = (host.top + 14) + 'px';
        document.body.appendChild(t);
        setTimeout(function () { t.classList.add('sp-out'); }, 1700);
        setTimeout(function () { t.remove(); }, 2100);
    }

    // ---- slots ------------------------------------------------------------------------------------------------------

    function spSlotStyle(slot, kind) {
        if (!slot) return null;
        if (slot[kind] !== undefined) return slot[kind];
        if (kind === 'label' && slot.node !== undefined) return slot.node;
        if (kind === 'node' && slot.label !== undefined) return slot.label;
        return null;
    }

    function spSlotKinds(slot) {
        return ['node', 'edge', 'label'].filter(function (k) { return slot && slot[k] !== undefined; });
    }

    /** What Ctrl+Shift+# stores for the selection: { slot, what }. */
    function spCapture(graph) {
        var model = graph.getModel(), cells = graph.getSelectionCells();
        if (!cells.length) return { slot: { node: spObjectStyle(graph.currentVertexStyle) }, what: 'the default node style' };
        var by = { node: [], edge: [], label: [] };
        cells.forEach(function (c) { by[spKind(graph, c)].push(model.getStyle(c) || ''); });
        var kinds = ['node', 'edge', 'label'].filter(function (k) { return by[k].length; });
        var slot = {};
        kinds.forEach(function (k) { slot[k] = spCommon(by[k]); });
        if (kinds.length > 1) return { slot: slot, what: 'a 3-way slot (' + kinds.join(', ') + ')' };
        var k = kinds[0], alike = by[k].every(function (s) { return s === by[k][0]; });
        if (alike) return { slot: slot, what: 'the selected ' + k + ' style' };
        if (slot[k]) return { slot: slot, what: 'the styles the ' + by[k].length + ' ' + k + 's share' };
        return { slot: { node: spObjectStyle(graph.currentVertexStyle) }, what: 'the default node style (nothing in common)' };
    }

    function spRefreshSlots(flash, shake) {
        Array.prototype.forEach.call(document.querySelectorAll('.sp-slots'), function (bar) { if (bar._render) bar._render(flash, shake); });
    }

    function spStore(ui, digit, slot, what) {
        slot.at = Date.now();
        spSlots.items[digit] = slot;
        spSaveSlots();
        spView.lastSlot = digit;
        spSaveView();
        spToast(ui, 'Slot ' + digit + ' ← ' + what, 'store');
        spRefreshSlots(digit);
    }

    function spApplySlot(ui, digit, cells) {
        var graph = ui.editor.graph, slot = spSlots.items[digit];
        if (!slot) {
            spToast(ui, 'Slot ' + digit + ' is empty — Ctrl+Shift+' + digit + ' stores the selection\'s style', 'warn');
            spRefreshSlots(null, digit);
            return;
        }
        cells = cells || graph.getSelectionCells();
        if (!cells.length) {
            spToast(ui, 'Select something to paint with slot ' + digit, 'warn');
            return;
        }
        var changed = spUpdate(graph, cells, function (c, style) {
            var s = spSlotStyle(slot, spKind(graph, c));
            return s === null ? null : spCombine(style, s, slot.patch);
        });
        if (!changed.length) spToast(ui, 'Slot ' + digit + ' has no ' + spKind(graph, cells[0]) + ' style', 'warn');
        spView.lastSlot = digit;
        spSaveView();
        spRefreshSlots(digit);
    }

    function spMakeDefault(ui, digit, quiet) {
        var graph = ui.editor.graph, slot = spSlots.items[digit];
        if (!slot) {
            if (!quiet) spToast(ui, 'Slot ' + digit + ' is empty', 'warn');
            return;
        }
        var node = slot.node !== undefined ? slot.node : slot.label;
        if (node !== undefined) {
            var own = parseStyle(node).own;
            if (slot.patch) {
                var merged = window.mxUtils.clone(graph.currentVertexStyle || {});
                for (var k in own) merged[k] = own[k];
                own = merged;
            }
            graph.currentVertexStyle = own;
        }
        if (slot.edge !== undefined) graph.currentEdgeStyle = parseStyle(slot.edge).own;
        spSlots.defaultSlot = digit;
        spSaveSlots();
        if (!quiet) {
            guard('stylePanel.styleChanged', function () {
                ui.fireEvent(new window.mxEventObject('styleChanged', 'keys', [], 'values', [], 'cells', []));
            });
            spToast(ui, 'New cells now get slot ' + digit + '\'s style', 'default');
            spRefreshSlots(digit);
        }
    }

    function spClear(ui, digit) {
        if (!spSlots.items[digit]) return;
        delete spSlots.items[digit];
        if (spSlots.defaultSlot === digit) spSlots.defaultSlot = null;
        spSaveSlots();
        spToast(ui, 'Slot ' + digit + ' cleared', 'clear');
        spRefreshSlots(digit);
    }

    function spSwap(ui, a, b) {
        if (a === b) return;
        var x = spSlots.items[a], y = spSlots.items[b];
        if (x) spSlots.items[b] = x; else delete spSlots.items[b];
        if (y) spSlots.items[a] = y; else delete spSlots.items[a];
        if (spSlots.defaultSlot === a) spSlots.defaultSlot = b; else if (spSlots.defaultSlot === b) spSlots.defaultSlot = a;
        spSaveSlots();
        spToast(ui, y ? 'Slots ' + a + ' and ' + b + ' swapped' : 'Moved to slot ' + b, 'store');
        spRefreshSlots(b);
    }

    /** What a dragged thing becomes when it is stored in a slot. */
    function spSlotFromPayload(p) {
        switch (p.t) {
            case 'patch': return { node: spPatchString(p.keys), edge: spPatchString(spEdgeKeys(p.keys)), patch: true };
            case 'color': return { node: 'fillColor=' + p.color + ';', edge: 'strokeColor=' + p.color + ';', label: 'fontColor=' + p.color + ';', patch: true };
            case 'style': var s = {}; s[p.kind] = p.style; return s;
        }
        return null;
    }

    function spEdgeKeys(keys) {
        var out = {};
        for (var k in keys) if (SP_FILL_KEYS.indexOf(k) < 0) out[k] = keys[k];
        return out;
    }

    function spPayloadText(p) {
        switch (p.t) {
            case 'slot': return 'Slot ' + p.digit;
            case 'patch': return spPatchString(p.keys);
            case 'color': return p.color;
            case 'style': return p.style;
        }
        return '';
    }

    // ---- drag and drop ----------------------------------------------------------------------------------------------

    function spDragEnd() {
        spDrag = null;
        document.body.classList.remove('sp-drag-on');
        Array.prototype.forEach.call(document.querySelectorAll('.sp-over'), function (e) { e.classList.remove('sp-over'); });
        if (spCanvasDrop) spCanvasDrop.clear();
    }

    /** Makes an element draggable: payload() is what it carries, label what the drag chip says. */
    function spDraggable(elm, ui, payload, label, swatch) {
        elm.draggable = true;
        elm.addEventListener('dragstart', function (e) {
            var p = payload();
            if (!p) { e.preventDefault(); return; }
            spDrag = p;
            e.dataTransfer.effectAllowed = 'copyMove';
            e.dataTransfer.setData('text/plain', spPayloadText(p));
            guard('stylePanel.drag', function () { e.dataTransfer.setData(SP_MIME, JSON.stringify(p)); });
            var ghost = spEl('div', 'sp-ghost');
            var dot = spEl('i');
            if (swatch) swatch(dot); else dot.style.background = p.color || '#3fb7f0';
            ghost.appendChild(dot);
            ghost.appendChild(document.createTextNode(label || spPayloadText(p)));
            document.body.appendChild(ghost);
            e.dataTransfer.setDragImage(ghost, 14, 14);
            setTimeout(function () { ghost.remove(); }, 0);
            elm.classList.add('sp-dragging');
            // a frame later: changing the page as the drag starts would cancel it
            setTimeout(function () { if (spDrag) document.body.classList.add('sp-drag-on'); }, 0);
        });
        elm.addEventListener('dragend', function () { elm.classList.remove('sp-dragging'); spDragEnd(); });
    }

    function spDropTarget(elm, accept, drop) {
        elm.addEventListener('dragover', function (e) {
            if (!spDrag || !accept(spDrag)) return;
            e.preventDefault();
            e.dataTransfer.dropEffect = 'copy';
            elm.classList.add('sp-over');
        });
        elm.addEventListener('dragleave', function (e) {
            if (!e.relatedTarget || !elm.contains(e.relatedTarget)) elm.classList.remove('sp-over');
        });
        elm.addEventListener('drop', function (e) {
            if (!spDrag || !accept(spDrag)) return;
            e.preventDefault();
            e.stopPropagation();
            var p = spDrag;
            spDragEnd();
            guard('stylePanel.drop', function () { drop(p, e); });
        });
    }

    /** Applies a dragged thing to cells (a drop on the canvas, a click). */
    function spApplyPayload(ui, p, cells, e) {
        var graph = ui.editor.graph;
        switch (p.t) {
            case 'slot': return spApplySlot(ui, p.digit, cells);
            case 'patch': return spSetKeys(graph, cells, p.keys);
            case 'color': return spApplyColor(graph, cells, p.color, e && e.shiftKey ? 'stroke' : e && (e.ctrlKey || e.altKey) ? 'font' : null);
            case 'style':
                var changed = spUpdate(graph, cells, function (c, style) {
                    var kind = spKind(graph, c);
                    return kind === p.kind || (kind !== 'edge' && p.kind !== 'edge') ? spCombine(style, p.style, false) : null;
                });
                if (!changed.length) spToast(ui, 'That is a' + (p.kind === 'edge' ? ' connector' : ' shape') + ' style', 'warn');
                return changed;
        }
    }

    /** A drop on empty canvas: a new node in the dropped style, where it was dropped. */
    function spDropNew(ui, p, pt) {
        var graph = ui.editor.graph, model = graph.getModel();
        var style = null, label = false;
        if (p.t === 'slot') {
            var slot = spSlots.items[p.digit];
            style = spSlotStyle(slot, 'node');
            if (style !== null && slot.patch) style = 'whiteSpace=wrap;html=1;' + style;
            label = slot && slot.node === undefined && slot.label !== undefined;
        } else if (p.t === 'patch') style = 'whiteSpace=wrap;html=1;' + spPatchString(p.keys);
        else if (p.t === 'color') style = 'whiteSpace=wrap;html=1;fillColor=' + p.color + ';';
        else if (p.t === 'style' && p.kind !== 'edge') { style = p.style; label = p.kind === 'label'; }
        if (style === null || style === undefined) {
            spToast(ui, 'Drop connector styles on a connector', 'warn');
            return;
        }
        var w = label ? 60 : 120, h = label ? 30 : 60;
        var s = graph.view.scale, t = graph.view.translate;
        var x = pt.x / s - t.x - w / 2, y = pt.y / s - t.y - h / 2;
        if (graph.isGridEnabled()) { x = graph.snap(x); y = graph.snap(y); }
        var vertex;
        model.beginUpdate();
        try {
            vertex = graph.insertVertex(graph.getDefaultParent(), null, label ? 'Text' : '', x, y, w, h, style);
        } finally {
            model.endUpdate();
        }
        graph.setSelectionCell(vertex);
        spFlash(graph, [vertex]);
    }

    var spCanvasDrop = null;

    function installCanvasDrop(ui) {
        var graph = ui.editor.graph, container = graph.container;
        var highlight = null, last;

        function clear() {
            if (highlight) { highlight.destroy(); highlight = null; }
            last = undefined;
        }
        spCanvasDrop = { clear: clear };

        function hit(e) {
            var pt = window.mxUtils.convertPoint(container, e.clientX, e.clientY);
            return { pt: pt, cell: graph.getCellAt(pt.x, pt.y) };
        }

        container.addEventListener('dragover', function (e) {
            if (!spDrag) return;
            e.preventDefault();
            e.stopPropagation();
            e.dataTransfer.dropEffect = 'copy';
            var h = hit(e);
            if (h.cell === last) return;
            clear();
            last = h.cell;
            var st = h.cell && graph.view.getState(h.cell);
            if (st && window.mxCellHighlight) {
                highlight = new window.mxCellHighlight(graph, spDrag.t === 'color' ? spDrag.color : '#7a4fd6', 4, true);
                highlight.highlight(st);
            }
        }, true);
        container.addEventListener('dragleave', function (e) {
            if (!e.relatedTarget || !container.contains(e.relatedTarget)) clear();
        }, true);
        container.addEventListener('drop', function (e) {
            if (!spDrag) return;
            e.preventDefault();
            e.stopPropagation();
            var p = spDrag, h = hit(e);
            spDragEnd();
            guard('stylePanel.canvasDrop', function () {
                if (!h.cell) return spDropNew(ui, p, h.pt);
                var cells = graph.isCellSelected(h.cell) ? graph.getSelectionCells() : [h.cell];
                spApplyPayload(ui, p, cells, e);
            });
        }, true);
    }

    // ---- the heads-up display and the keys --------------------------------------------------------------------------

    var SP_MODES = {
        paint: { title: 'Slots — Ctrl+digit paints the selection', color: '#3fb7f0' },
        store: { title: 'Store — tap a digit to keep ', color: '#5cb85c' },
        default: { title: 'Default — tap a digit to make it the style of new cells', color: '#6c8ebf' },
        clear: { title: 'Clear — tap a digit to forget its style', color: '#e53935' }
    };

    var spHud = { el: null, mode: null, timer: 0 };

    function spModeOf(e) {
        var ctrl = e.ctrlKey || e.metaKey;
        if (ctrl && e.shiftKey && !e.altKey) return 'store';
        if (ctrl && e.altKey && !e.shiftKey) return 'clear';
        if (!ctrl && e.altKey && e.shiftKey) return 'default';
        if (ctrl && !e.altKey && !e.shiftKey) return 'paint';
        return null;
    }

    function spHudHide() {
        clearTimeout(spHud.timer);
        spHud.timer = 0;
        if (spHud.el) { spHud.el.remove(); spHud.el = null; }
        spHud.mode = null;
    }

    function spHudShow(ui, mode) {
        var graph = ui.editor.graph;
        var info = SP_MODES[mode];
        if (!info) return spHudHide();
        if (spHud.el && spHud.mode === mode) return;
        if (spHud.el) spHud.el.remove();
        var hud = spEl('div', 'sp-hud');
        hud.style.borderTopColor = info.color;
        var title = spEl('div', 'sp-hud-title');
        title.appendChild(spIcon(mode === 'clear' ? 'trash' : mode === 'store' ? 'down' : mode === 'default' ? 'star' : 'bucket', 14));
        title.appendChild(document.createTextNode(info.title + (mode === 'store' ? spCapture(graph).what : '')));
        hud.appendChild(title);
        hud.appendChild(spSlotBar(ui, mode).root);
        var box = graph.container.getBoundingClientRect();
        hud.style.left = (box.left + box.width / 2) + 'px';
        hud.style.top = Math.max(box.top + 8, box.bottom - 118) + 'px';
        document.body.appendChild(hud);
        spHud.el = hud;
        spHud.mode = mode;
    }

    /**
     * Takes draw.io's own bindings off the keys the slots and swatches use: Ctrl / Ctrl+Shift / Alt+Shift / Ctrl+Alt + digit
     * (Ctrl+0 custom zoom, Ctrl+Shift+6 adaptive colors) and Alt+F/Y/L/T/H, Alt+1..8, Alt+Shift+Y; the menus stop showing
     * the shortcuts that went. VERIFY on a version change: ui.keyHandler.controlKeys / controlShiftKeys / normalKeys,
     * ui.altActions / altShiftActions / ctrlAltActions, action.shortcut.
     */
    function unbindConflictingKeys(ui) {
        var kh = ui.keyHandler;
        var codes = [];
        for (var c = 48; c <= 57; c++) codes.push(c);
        for (var n = 96; n <= 105; n++) codes.push(n);
        var taken = [];
        codes.forEach(function (code) {
            [kh && kh.controlKeys, kh && kh.controlShiftKeys, ui.altShiftActions, ui.ctrlAltActions, ui.altActions].forEach(function (map) {
                if (map && map[code]) { taken.push(code); delete map[code]; }
            });
        });
        [70, 89, 76, 84, 72].forEach(function (code) { if (ui.altActions && ui.altActions[code]) delete ui.altActions[code]; });
        if (ui.altShiftActions && ui.altShiftActions[89]) delete ui.altShiftActions[89];
        ['customZoom', 'adaptiveColors'].forEach(function (name) {
            var a = ui.actions.get(name);
            if (a && /(^|\+)(0|6)$/.test(a.shortcut || '')) a.shortcut = null;
        });
        log('unbound draw.io keys: ' + taken.join(', '));
    }

    /**
     * Ctrl+C / X / V that always reach draw.io. draw.io catches the native copy and paste by focusing a hidden editable
     * element (ui.clipboardElt) when Ctrl goes down; when that did not happen (the focus was elsewhere, Ctrl went down outside
     * the editor), the key would do nothing. Then the key runs draw.io's own Copy / Cut / Paste action, as the menus do.
     * Typing in a field or a label is left alone. VERIFY on a version change: ui.clipboardElt, the copy / cut / paste actions.
     */
    function installClipboardKeys(ui) {
        var graph = ui.editor.graph;
        var ACTIONS = { KeyC: 'copy', KeyX: 'cut', KeyV: 'paste' };
        document.addEventListener('keydown', function (e) {
            var name = (e.ctrlKey || e.metaKey) && !e.altKey && !e.shiftKey ? ACTIONS[e.code] : null;
            if (!name) return;
            guard('clipboardKeys', function () {
                var t = e.target, active = document.activeElement;
                if (active && active === ui.clipboardElt) return;   // draw.io's own path is ready
                if (graph.isEditing() || (ui.dialogs && ui.dialogs.length) || !graph.isEnabled()) return;
                if (t && t !== ui.typingShim && (t.isContentEditable || /^(TEXTAREA|SELECT)$/.test(t.tagName) ||
                          (t.tagName === 'INPUT' && !/^(checkbox|radio|button|range|color)$/i.test(t.type)))) return;
                var action = ui.actions.get(name);
                if (!action || (typeof action.isEnabled === 'function' && !action.isEnabled())) return;
                e.preventDefault();
                e.stopImmediatePropagation();
                action.funct();
                log('clipboard key ran the ' + name + ' action');
            });
        }, true);
    }

    function installStyleKeys(ui) {
        var graph = ui.editor.graph;

        // Typing somewhere: not the hidden element draw.io focuses while Ctrl is down (ui.clipboardElt, to catch the native
        // copy / paste) or its typing shim, nor a checkbox / button-like input of the panels.
        function busy(e) {
            if (graph.isEditing() || (ui.dialogs && ui.dialogs.length)) return true;
            var t = e.target;
            if (!t || t === ui.clipboardElt || t === ui.typingShim) return false;
            if (t.tagName === 'INPUT') return !/^(checkbox|radio|button|range|color|submit|reset)$/i.test(t.type);
            return !!(t.isContentEditable || /^(TEXTAREA|SELECT)$/.test(t.tagName));
        }

        function digitOf(e) {
            var m = /^(?:Digit|Numpad)(\d)$/.exec(e.code || '');
            if (m) return m[1];
            var k = e.keyCode;
            return k >= 48 && k <= 57 ? String(k - 48) : k >= 96 && k <= 105 ? String(k - 96) : null;
        }

        unbindConflictingKeys(ui);

        function deck() {
            return Array.prototype.filter.call(document.querySelectorAll('.sp-deck'), function (d) { return d.offsetWidth > 0; })[0] || null;
        }

        document.addEventListener('keydown', function (e) {
            if (e.repeat && !digitOf(e)) return;
            guard('styleKeys', function () {
                if (busy(e)) { spHudHide(); return; }
                var digit = digitOf(e), mode = spModeOf(e);

                if (digit && mode) {
                    e.preventDefault();
                    e.stopImmediatePropagation();
                    if (e.repeat) return;
                    if (mode === 'paint') spApplySlot(ui, digit);
                    else if (mode === 'store') { var c = spCapture(graph); spStore(ui, digit, c.slot, c.what); }
                    else if (mode === 'default') spMakeDefault(ui, digit);
                    else if (mode === 'clear') spClear(ui, digit);
                    return;
                }

                // holding the modifiers for a moment shows the slots for that mode
                if (/^(Control|Shift|Alt|Meta)$/.test(e.key)) {
                    clearTimeout(spHud.timer);
                    if (!mode) { spHudHide(); return; }
                    if (spHud.el) { spHudShow(ui, mode); return; }
                    spHud.timer = setTimeout(function () { guard('styleKeys.hud', function () { spHudShow(ui, mode); }); }, 550);
                    return;
                }
                spHudHide();

                // Alt+letter: the swatch tabs; Alt+1..8: the quick fills; Alt+Shift+Y: add a color to the palette
                var d = deck();
                if (!d || e.ctrlKey || e.metaKey || !e.altKey) return;
                var letter = (e.code || '').replace(/^Key/, '');
                if (e.shiftKey && letter === 'Y') {
                    e.preventDefault();
                    d._show('palette', true, 2);
                    var input = d.querySelector('.sp-addbar input.sp-text');
                    if (input) input.focus();
                    return;
                }
                if (e.shiftKey) return;
                var tab = SP_TABS.filter(function (t) { return t.key === letter; })[0];
                if (tab) {
                    e.preventDefault();
                    e.stopImmediatePropagation();
                    d._show(tab.id, true);
                } else if (digit && digit !== '0' && digit !== '9' && graph.getSelectionCount() > 0) {
                    e.preventDefault();
                    e.stopImmediatePropagation();
                    spApplyColor(graph, graph.getSelectionCells(), SP_QUICK_FILLS[parseInt(digit, 10) - 1]);
                }
            });
        }, true);

        document.addEventListener('keyup', function (e) {
            if (!/^(Control|Shift|Alt|Meta)$/.test(e.key)) return;
            var mode = spModeOf(e);
            if (!mode) spHudHide();
            else if (spHud.el) spHudShow(ui, mode);
            else clearTimeout(spHud.timer);
        }, true);
        document.addEventListener('mousedown', function () { clearTimeout(spHud.timer); }, true);
        window.addEventListener('blur', spHudHide);
    }

    // ---- history ----------------------------------------------------------------------------------------------------

    function installStyleHistory(graph) {
        var model = graph.getModel(), pending = 0;
        model.addListener(window.mxEvent.CHANGE, function (sender, evt) {
            guard('stylePanel.history', function () {
                var edit = evt.getProperty('edit');
                var changes = (edit && edit.changes) || evt.getProperty('changes') || [];
                var seen = [];
                changes.forEach(function (c) {
                    if (!(window.mxStyleChange && c instanceof window.mxStyleChange) || seen.indexOf(c.cell) >= 0) return;
                    seen.push(c.cell);
                    var style = model.getStyle(c.cell);
                    if (!style || !model.contains(c.cell)) return;
                    var kind = spKind(graph, c.cell);
                    spHistory = spHistory.filter(function (h) { return h.style !== style || h.kind !== kind; });
                    spHistory.unshift({ style: style, kind: kind });
                });
                if (!seen.length) return;
                if (spHistory.length > 48) spHistory.length = 48;
                clearTimeout(pending);
                pending = setTimeout(function () { writeStored(SP_HISTORY_KEY, spHistory); }, 400);
            });
        });
    }

    // ---- building blocks --------------------------------------------------------------------------------------------

    /** A card: a rail (its name, turned; click to fold) and a body built by build(body, setRail). */
    function spCard(id, title, build, opts) {
        opts = opts || {};
        var card = spEl('div', 'sp-card');
        card.setAttribute('data-card', id);
        var rail = spEl('div', 'sp-rail' + (opts.inkRail ? ' sp-ink-rail' : ''));
        var body = spEl('div', 'sp-body' + (opts.flush ? ' sp-flush' : ''));
        var chev = null, label = spEl('div', 'sp-rail-label', title), chip = null;
        card.appendChild(rail);
        card.appendChild(body);

        function setRail(text, color) {
            label.textContent = text;
            if (color === undefined) return;
            if (!chip) { chip = spEl('div', 'sp-rail-chip'); rail.appendChild(chip); }
            chip.style.background = color || 'transparent';
            chip.style.display = color ? '' : 'none';
        }

        function render() {
            var folded = !!(opts.folded ? opts.folded.get() : spView.folded[id]);
            if (chev) chev.remove();
            chev = spIcon(folded ? 'chevR' : 'chevD', 12);
            rail.insertBefore(chev, rail.firstChild);
            rail.title = (folded ? 'Open ' : 'Fold ') + title;
            card.classList.toggle('sp-folded', folded);
            if (opts.keep) { opts.keep(body, folded); return; }
            body.innerHTML = '';
            label.textContent = folded && opts.short ? opts.short : title; // the turned name sets the card's least height
            body.classList.toggle('sp-compact', folded && !!opts.compact);
            if (folded && opts.compact) {
                // folded: the condensed version (checkboxes, one row), not nothing
                guard('stylePanel.' + id + '.compact', function () { opts.compact(body, setRail); });
            } else if (folded) {
                var line = spEl('div', 'sp-folded-line', title + ' …');
                line.addEventListener('click', toggle);
                body.appendChild(line);
            } else {
                guard('stylePanel.' + id, function () { build(body, setRail); });
            }
        }

        function toggle() {
            var folded = !!(opts.folded ? opts.folded.get() : spView.folded[id]);
            if (opts.folded) opts.folded.set(!folded); else spView.folded[id] = !folded;
            spSaveView();
            render();
        }

        rail.appendChild(label);
        rail.addEventListener('click', toggle);
        if (opts.chip !== undefined) setRail(title, opts.chip);
        render();
        return card;
    }

    /** Pages of items with dots on the left; the wheel turns the pages. */
    function spPaged(host, key, items, perPage, columns, renderItem, empty) {
        var pages = Math.max(1, Math.ceil(items.length / perPage));
        var page = Math.min(pages - 1, spView.pages[key] || 0);
        var wrap = spEl('div', 'sp-paged');
        var dots = spEl('div', 'sp-dots');
        var grid = spEl('div', 'sp-grid');
        grid.style.gridTemplateColumns = 'repeat(' + columns + ',minmax(0,1fr))';
        wrap.appendChild(dots);
        wrap.appendChild(grid);
        host.appendChild(wrap);

        function show(p, animate) {
            page = (p + pages) % pages;
            spView.pages[key] = page;
            spSaveView();
            dots.innerHTML = '';
            if (pages > 1)
                for (var i = 0; i < pages; i++) (function (i) {
                    var dot = spEl('div', 'sp-dot' + (i === page ? ' sp-on' : ''));
                    dot.title = 'Page ' + (i + 1);
                    dot.addEventListener('click', function () { show(i, true); });
                    dots.appendChild(dot);
                })(i);
            grid.innerHTML = '';
            grid.className = 'sp-grid' + (animate ? ' sp-in' : '');
            if (!items.length && empty) { grid.style.display = 'block'; grid.appendChild(spEl('div', 'sp-hint', empty)); return; }
            items.slice(page * perPage, page * perPage + perPage).forEach(function (item, i) { grid.appendChild(renderItem(item, page * perPage + i)); });
        }

        var wheelAt = 0;
        wrap.addEventListener('wheel', function (e) {
            if (pages < 2 || Date.now() - wheelAt < 180) return;
            e.preventDefault();
            wheelAt = Date.now();
            show(page + (e.deltaY > 0 ? 1 : -1), true);
        }, { passive: false });
        show(page, false);
        return { page: function () { return page; } };
    }

    function spCheck(label, checked, onChange, title) {
        var l = spEl('label', 'sp-check');
        var input = document.createElement('input');
        input.type = 'checkbox';
        input.checked = !!checked;
        input.addEventListener('change', function () { onChange(input.checked); });
        l.appendChild(input);
        l.appendChild(typeof label === 'string' ? document.createTextNode(label) : label);
        if (title) l.title = title;
        return l;
    }

    function spRadio(group, label, checked, onPick) {
        var l = spEl('label', 'sp-check');
        var input = document.createElement('input');
        input.type = 'radio';
        input.name = group;
        input.checked = !!checked;
        input.addEventListener('change', function () { if (input.checked) onPick(); });
        l.appendChild(input);
        l.appendChild(document.createTextNode(label));
        return l;
    }

    /**
     * A number that is edited in place: drag it (sideways, or up and down when vertical), scroll on it, or click it to type.
     * commit(value) runs once, when the drag, the scrolling or the typing ends.
     */
    function spScrub(value, title, commit, vertical) {
        var n = spEl('span', 'sp-num', String(value));
        n.title = title + ': ' + value + '\nDrag ' + (vertical ? 'up / down' : 'sideways') + ', scroll, or click to type';
        n.style.cursor = vertical ? 'ns-resize' : 'ew-resize';
        var drag = null, wheelTimer = 0, pending = value;

        n.addEventListener('pointerdown', function (e) {
            if (e.button !== 0 || n.querySelector('input')) return;
            drag = { x: e.clientX, y: e.clientY, cur: value, moved: false };
            n.setPointerCapture(e.pointerId);
            e.preventDefault();
        });
        n.addEventListener('pointermove', function (e) {
            if (!drag) return;
            var d = Math.round((vertical ? drag.y - e.clientY : e.clientX - drag.x) / 4);
            if (d) drag.moved = true;
            drag.cur = Math.max(0, value + d);
            n.textContent = drag.cur;
            n.classList.toggle('sp-live', drag.moved);
        });
        n.addEventListener('pointerup', function () {
            if (!drag) return;
            var d = drag;
            drag = null;
            n.classList.remove('sp-live');
            if (!d.moved) edit();
            else if (d.cur !== value) commit(d.cur);
        });
        n.addEventListener('pointercancel', function () { drag = null; n.textContent = value; n.classList.remove('sp-live'); });
        n.addEventListener('wheel', function (e) {
            e.preventDefault();
            pending = Math.max(0, pending + (e.deltaY < 0 ? 1 : -1));
            n.textContent = pending;
            n.classList.add('sp-live');
            clearTimeout(wheelTimer);
            wheelTimer = setTimeout(function () { n.classList.remove('sp-live'); if (pending !== value) commit(pending); }, 450);
        }, { passive: false });

        function edit() {
            var input = spEl('input', 'sp-text');
            input.type = 'number';
            input.min = '0';
            input.value = value;
            n.textContent = '';
            n.appendChild(input);
            input.focus();
            input.select();
            var done = false;
            function finish(ok) {
                if (done) return;
                done = true;
                var v = parseFloat(input.value);
                n.textContent = value;
                if (ok && !isNaN(v) && v >= 0 && v !== value) commit(v);
            }
            input.addEventListener('keydown', function (e) {
                e.stopPropagation();
                if (e.key === 'Enter') finish(true);
                else if (e.key === 'Escape') finish(false);
            });
            input.addEventListener('blur', function () { finish(true); });
        }
        return n;
    }

    function spColorSwatch(letter, value, title, onPick) {
        var l = spEl('label', 'sp-swatch');
        l.title = title;
        l.style.background = spColor(value, 'transparent');
        if (!value || value === 'none') l.classList.add('sp-checker');
        l.appendChild(spEl('span', null, letter));
        var input = document.createElement('input');
        input.type = 'color';
        input.value = spHex(value, '#ffffff');
        input.addEventListener('input', function () { l.style.background = input.value; });
        input.addEventListener('change', function () { onPick(input.value); });
        l.appendChild(input);
        return l;
    }

    function spSelect(options, value, title, onPick) {
        var sel = spEl('select', 'sp-select');
        sel.title = title;
        options.forEach(function (o) {
            var opt = spEl('option', null, o[1]);
            opt.value = o[0];
            if (String(o[0]) === String(value)) opt.selected = true;
            sel.appendChild(opt);
        });
        sel.addEventListener('change', function () { onPick(sel.value); });
        return sel;
    }

    // ---- the slot bar -----------------------------------------------------------------------------------------------

    /** The ten slots (two rows of five) and, beside them, a peek at a slot's node, label and connector styles. */
    function spSlotBar(ui, mode) {
        var graph = ui.editor.graph;
        var root = spEl('div', 'sp-slotwrap' + (mode ? ' sp-mode-' + mode : ''));
        var bar = spEl('div', 'sp-slots');
        var peek = spEl('div', 'sp-peek');
        root.appendChild(bar);
        root.appendChild(peek);

        function showPeek(digit) {
            peek.innerHTML = '';
            var slot = digit && spSlots.items[digit];
            if (mode === 'store') {
                slot = spCapture(graph).slot;
                peek.title = 'What will be stored';
            } else peek.title = slot ? 'Slot ' + digit : '';
            if (!slot) return;
            var node = spEl('div', 'sp-peek-node', 'N');
            var ns = spSlotStyle(slot, 'node');
            if (ns !== null) spPaint(node, graph, ns, 'node'); else node.style.opacity = '.25';
            peek.appendChild(node);
            var label = spEl('div', 'sp-peek-label', 'label');
            if (slot.label !== undefined) spPaint(label, graph, slot.label, 'label');
            label.style.background = 'transparent';
            label.style.border = '0';
            peek.appendChild(label);
            var svg = document.createElementNS(SVG_NS, 'svg');
            svg.setAttribute('width', '56');
            svg.setAttribute('height', '58');
            var es = slot.edge !== undefined ? spResolved(graph, slot.edge, 'edge') : null;
            var stroke = es ? spColor(es.strokeColor, spDark() ? '#e6e6e6' : '#333') : 'rgba(128,128,128,.4)';
            svg.innerHTML = '<path d="M14 52 H 30 V 22" fill="none" stroke="' + stroke + '" stroke-width="' + (es ? Math.min(3, parseFloat(es.strokeWidth) || 1.5) : 1.2) +
                '"' + (!es || es.dashed == 1 ? ' stroke-dasharray="3 2"' : '') + '/><path d="M26 27 L30 21 L34 27" fill="none" stroke="' + stroke + '" stroke-width="1.5"/>' +
                '<circle cx="12" cy="52" r="5" fill="none" stroke="currentColor" stroke-width="1.2"/><text x="12" y="55" text-anchor="middle" font-size="7" ' +
                'font-weight="bold" fill="currentColor">E</text>';
            peek.appendChild(svg);
        }

        function render(flash, shake) {
            bar.innerHTML = '';
            SP_DIGITS.forEach(function (digit) {
                var slot = spSlots.items[digit];
                var chip = spEl('div', 'sp-slot' + (slot ? '' : ' sp-empty') + (spSlots.defaultSlot === digit ? ' sp-default' : '') +
                    (spView.lastSlot === digit && !mode ? ' sp-last' : ''));
                var face = spEl('div', 'sp-slot-face', digit);
                var kinds = spSlotKinds(slot);
                if (slot) spPaint(face, graph, spSlotStyle(slot, kinds[0]) || '', kinds[0] === 'edge' ? 'node' : kinds[0]);
                face.style.borderRadius = '50%';
                chip.appendChild(face);
                if (slot) {
                    var badges = spEl('div', 'sp-badges');
                    kinds.forEach(function (k) { badges.appendChild(spEl('div', 'sp-badge sp-k-' + k, SP_KIND_LETTER[k])); });
                    chip.appendChild(badges);
                }
                chip.title = slot
                    ? 'Slot ' + digit + (slot.patch ? ' (swatch)' : '') + ' — ' + kinds.join(' + ') + (spSlots.defaultSlot === digit ? ', the default' : '') +
                      '\nClick or Ctrl+' + digit + ': paint the selection · Shift+click or Ctrl+Shift+' + digit + ': store the selection\n' +
                      'Alt+Shift+' + digit + ': make it the default · right-click or Ctrl+Alt+' + digit + ': clear · drag onto the canvas, another slot or the bin'
                    : 'Slot ' + digit + ' is free: Shift+click or Ctrl+Shift+' + digit + ' stores the selection\'s style; or drop a swatch here';
                if (flash === digit) chip.classList.add('sp-pop');
                if (shake === digit) chip.classList.add('sp-shake');

                if (!mode) {
                    chip.addEventListener('click', function (e) {
                        if (e.shiftKey) { var c = spCapture(graph); spStore(ui, digit, c.slot, c.what); }
                        else if (e.altKey) spMakeDefault(ui, digit);
                        else spApplySlot(ui, digit);
                    });
                    chip.addEventListener('contextmenu', function (e) { e.preventDefault(); spClear(ui, digit); });
                    chip.addEventListener('mouseenter', function () { showPeek(digit); });
                    spDraggable(chip, ui, function () { return spSlots.items[digit] ? { t: 'slot', digit: digit } : null; }, 'Slot ' + digit, function (dot) {
                        var s = spSlots.items[digit], k = spSlotKinds(s)[0];
                        spPaint(dot, graph, spSlotStyle(s, k) || '', k === 'edge' ? 'node' : k);
                        dot.style.borderRadius = '50%';
                    });
                    spDropTarget(chip, function () { return true; }, function (p) {
                        if (p.t === 'slot') spSwap(ui, p.digit, digit);
                        else { var s = spSlotFromPayload(p); if (s) spStore(ui, digit, s, p.t === 'color' ? p.color : p.t === 'style' ? 'a ' + p.kind + ' style' : 'a swatch'); }
                    });
                }
                bar.appendChild(chip);
            });
            showPeek(spView.lastSlot);
        }

        bar._render = render;
        bar.addEventListener('mouseleave', function () { showPeek(spView.lastSlot); });
        render();
        return { root: root, render: render };
    }

    function spSlotsCard(ui) {
        return spCard('slots', 'Slots', function (body) {
            var bar = spSlotBar(ui);
            body.appendChild(bar.root);
            var bin = spEl('div', 'sp-bin');
            bin.appendChild(spIcon('trash', 14));
            bin.appendChild(document.createTextNode('Drop a slot here to clear it'));
            spDropTarget(bin, function (p) { return p.t === 'slot' || (p.t === 'color' && spColors.indexOf(p.color) >= 0); }, function (p) {
                if (p.t === 'slot') spClear(ui, p.digit);
                else { spColors = spColors.filter(function (c) { return c !== p.color; }); writeStored(SP_COLORS_KEY, spColors); spRefreshDeck(); }
            });
            body.appendChild(bin);
            body.appendChild(spEl('div', 'sp-hint', 'Ctrl+# paint · Ctrl+Shift+# store · Alt+Shift+# default · Ctrl+Alt+# clear'));
        }, { inkRail: true, compact: function (body) { body.appendChild(spSlotBar(ui).root); } });
    }

    // ---- the swatch deck --------------------------------------------------------------------------------------------

    function spRefreshDeck() {
        Array.prototype.forEach.call(document.querySelectorAll('.sp-deck'), function (d) { if (d._show) d._show(spView.tab, false); });
    }

    function spSchemes() {
        var rows = (window.StyleFormatPanel && window.StyleFormatPanel.prototype.defaultColorSchemes) || [];
        var all = [];
        rows.forEach(function (row) { (row || []).forEach(function (s) { all.push(s); }); });
        return all;
    }

    function spSchemeKeys(s) {
        return { fillColor: s.fill || null, strokeColor: s.stroke || null, fontColor: s.font || null, gradientColor: s.gradient || null };
    }

    function spDeckCard(ui, sstate) {
        return spCard('deck', 'Swatches', function (body, setRail) {
            var graph = ui.editor.graph;
            var deck = spEl('div', 'sp-deck');
            var tabs = spEl('div', 'sp-tabs');
            var ink = spEl('div', 'sp-ink');
            var pane = spEl('div', 'sp-pane');
            tabs.appendChild(ink);
            deck.appendChild(tabs);
            deck.appendChild(pane);
            body.appendChild(deck);

            var buttons = {};
            SP_TABS.forEach(function (t, i) {
                var b = spEl('div', 'sp-tab');
                b.appendChild(spEl('b', null, t.label));
                b.appendChild(spEl('small', null, '⌥' + t.key));
                b.title = t.label + ' (Alt+' + t.key + ')';
                b.addEventListener('click', function () { show(t.id, true); });
                b._index = i;
                buttons[t.id] = b;
                tabs.appendChild(b);
            });

            var fill = sstate.style ? sstate.style.fillColor : null;
            function show(id, animate, page) {
                if (!buttons[id]) id = 'styles';
                spView.tab = id;
                if (page !== undefined) spView.pages[id] = page;
                spSaveView();
                for (var k in buttons) buttons[k].classList.toggle('sp-on', k === id);
                ink.style.transition = animate ? '' : 'none';
                ink.style.transform = 'translateX(' + buttons[id]._index * 100 + '%)';
                pane.innerHTML = '';
                pane.className = 'sp-pane' + (animate ? ' sp-in' : '');
                var label = SP_TABS[buttons[id]._index].label;
                guard('stylePanel.tab.' + id, function () { SP_TAB_BUILDERS[id](ui, sstate, pane); });
                var p = spView.pages[id];
                setRail(label + (p ? ' ' + (p + 1) : ''), spColor(fill, null) || 'transparent');
            }
            deck._show = show;
            show(spView.tab, false);
        }, {
            flush: true, chip: null,
            // folded: one row of quick fills and one of the first styles
            compact: function (body) {
                var graph = ui.editor.graph;
                var fills = spEl('div', 'sp-grid');
                fills.style.gridTemplateColumns = 'repeat(8,minmax(0,1fr))';
                SP_QUICK_FILLS.forEach(function (color, i) {
                    var t = spEl('div', 'sp-tile');
                    t.style.cssText += 'height:16px;background:' + color + ';color:#222;';
                    t.title = color + ' (Alt+' + (i + 1) + ')';
                    t.addEventListener('click', function () { spApplyColor(graph, graph.getSelectionCells(), color); });
                    spDraggable(t, ui, function () { return { t: 'color', color: color }; }, color);
                    fills.appendChild(t);
                });
                body.appendChild(fills);
                var styles = spEl('div', 'sp-grid');
                styles.style.cssText = 'grid-template-columns:repeat(8,minmax(0,1fr));margin-top:4px;';
                spSchemes().slice(0, 8).forEach(function (scheme, i) {
                    var keys = spSchemeKeys(scheme), style = spPatchString(keys);
                    var t = spEl('div', 'sp-tile');
                    spPaint(t, graph, style, 'node');
                    t.style.height = '16px';
                    t.style.borderRadius = '3px';
                    t.title = 'Style ' + (i + 1);
                    t.addEventListener('click', function () { spSetKeys(graph, graph.getSelectionCells(), keys); });
                    spDraggable(t, ui, function () { return { t: 'patch', keys: keys }; }, 'Style ' + (i + 1));
                    styles.appendChild(t);
                });
                body.appendChild(styles);
            }
        });
    }

    function spFillsTab(ui, sstate, pane) {
        var graph = ui.editor.graph, cells = graph.getSelectionCells(), s = sstate.style || {};
        var edgesOnly = cells.length > 0 && (sstate.vertices || []).length === 0;
        function set(keys) { spSetKeys(graph, graph.getSelectionCells(), keys); }

        if (!cells.length) pane.appendChild(spEl('div', 'sp-hint', 'Select shapes to fill them, or drag a fill onto the canvas.'));
        else if (edgesOnly) {
            pane.appendChild(spEl('div', 'sp-msg', 'Connector line'));
            var r = spEl('div', 'sp-row');
            r.appendChild(spColorSwatch('L', s.strokeColor, 'Line color', function (v) { set({ strokeColor: v }); }));
            r.appendChild(spColorSwatch('T', s.fontColor, 'Label color', function (v) { set({ fontColor: v }); }));
            var width = document.createElement('input');
            width.type = 'range'; width.min = '1'; width.max = '8'; width.step = '1'; width.className = 'sp-range';
            width.value = s.strokeWidth || 1;
            width.title = 'Line width';
            width.addEventListener('change', function () { set({ strokeWidth: width.value }); });
            r.appendChild(width);
            pane.appendChild(r);
        } else if (s.fillColor === 'none' || sstate.fill === false) {
            pane.appendChild(spEl('div', 'sp-msg', sstate.fill === false ? 'This shape cannot be filled.' : 'Fill color for this shape is disabled.'));
            if (sstate.fill !== false) {
                var r2 = spEl('div', 'sp-row');
                var def = spEl('button', 'sp-btn');
                def.appendChild(spIcon('bucket', 14));
                def.appendChild(document.createTextNode('Enable default fill'));
                def.addEventListener('click', function () { set({ fillColor: 'default' }); });
                r2.appendChild(def);
                if (spView.lastFill) {
                    var last = spEl('button', 'sp-btn');
                    var dot = spEl('span', 'sp-rail-chip');
                    dot.style.background = spView.lastFill;
                    last.appendChild(dot);
                    last.appendChild(document.createTextNode('Last color'));
                    last.addEventListener('click', function () { set({ fillColor: spView.lastFill }); });
                    r2.appendChild(last);
                }
                pane.appendChild(r2);
            }
        } else {
            var gradient = s.gradientColor && s.gradientColor !== 'none';
            var row = spEl('div', 'sp-row');
            row.appendChild(spSelect([['solid', '■ Solid'], ['gradient', '◩ Gradient']], gradient ? 'gradient' : 'solid', 'Fill type', function (v) {
                set(v === 'gradient' ? { gradientColor: spView.lastFill && spView.lastFill !== s.fillColor ? spView.lastFill : '#7ea6e0' } : { gradientColor: null });
            }));
            if (gradient)
                row.appendChild(spSelect([['south', '↓ South'], ['north', '↑ North'], ['east', '→ East'], ['west', '← West'], ['radial', '◎ Radial']],
                    s.gradientDirection || 'south', 'Gradient direction', function (v) { set({ gradientDirection: v === 'south' ? null : v }); }));
            pane.appendChild(row);
            var colors = spEl('div', 'sp-row');
            colors.appendChild(spColorSwatch('F', s.fillColor, 'Fill color', function (v) { spApplyColor(graph, graph.getSelectionCells(), v, 'fill'); }));
            if (gradient) colors.appendChild(spColorSwatch('G', s.gradientColor, 'Gradient color', function (v) { set({ gradientColor: v }); }));
            colors.appendChild(spColorSwatch('L', s.strokeColor, 'Line color', function (v) { set({ strokeColor: v }); }));
            var none = spEl('button', 'sp-btn');
            none.appendChild(spIcon('noFill', 14));
            none.title = 'No fill';
            none.addEventListener('click', function () { set({ fillColor: 'none' }); });
            colors.appendChild(none);
            pane.appendChild(colors);
            var op = spEl('div', 'sp-row');
            op.appendChild(spEl('span', null, 'Opacity'));
            var range = document.createElement('input');
            range.type = 'range'; range.min = '0'; range.max = '100'; range.step = '5'; range.className = 'sp-range';
            range.value = s.fillOpacity !== undefined ? s.fillOpacity : 100;
            var val = spEl('span', null, range.value + '%');
            range.addEventListener('input', function () { val.textContent = range.value + '%'; });
            range.addEventListener('change', function () { set({ fillOpacity: range.value === '100' ? null : range.value }); });
            op.appendChild(range);
            op.appendChild(val);
            pane.appendChild(op);
        }

        // the quick fills, Alt+1..8
        var quick = spEl('div', 'sp-grid');
        quick.style.gridTemplateColumns = 'repeat(8,minmax(0,1fr))';
        quick.style.marginTop = '5px';
        SP_QUICK_FILLS.forEach(function (color, i) {
            var t = spEl('div', 'sp-tile');
            t.style.background = color;
            t.style.color = '#222';
            t.appendChild(spEl('b', null, '⌥' + (i + 1)));
            t.title = color + ' (Alt+' + (i + 1) + ')';
            t.addEventListener('click', function () { spApplyColor(graph, graph.getSelectionCells(), color, edgesOnly ? null : 'fill'); });
            spDraggable(t, ui, function () { return { t: 'color', color: color }; }, color);
            quick.appendChild(t);
        });
        pane.appendChild(quick);
    }

    function spStylesTab(ui, sstate, pane) {
        var graph = ui.editor.graph;
        var schemes = spSchemes();
        var s = sstate.style || {};
        spPaged(pane, 'styles', schemes, 24, 8, function (scheme, i) {
            var keys = spSchemeKeys(scheme);
            var t = spEl('div', 'sp-tile');
            var style = spPatchString(keys);
            spPaint(t, graph, style, 'node');
            t.style.borderRadius = '3px';
            if (scheme.fill === 'none') t.classList.add('sp-checker');
            t.appendChild(spEl('b', null, String(i + 1)));
            t.title = 'Style ' + (i + 1) + (scheme.fill || scheme.stroke ? ': ' + [scheme.fill, scheme.stroke, scheme.font].filter(Boolean).join(' / ') : ': the default colors') +
                '\nClick to apply · drag onto a cell, the canvas or a slot';
            if ((s.fillColor || '') === (scheme.fill || '') && (s.strokeColor || '') === (scheme.stroke || '') && sstate.cells && sstate.cells.length)
                t.style.boxShadow = '0 0 0 2px #ff2d95';
            t.addEventListener('click', function () { spSetKeys(graph, graph.getSelectionCells(), keys); });
            spDraggable(t, ui, function () { return { t: 'patch', keys: keys }; }, 'Style ' + (i + 1), function (dot) { spPaint(dot, graph, style, 'node'); dot.style.borderRadius = '50%'; });
            return t;
        });
    }

    function spHsl(h, s, l) {
        s /= 100; l /= 100;
        var k = function (n) { return (n + h / 30) % 12; };
        var a = s * Math.min(l, 1 - l);
        var f = function (n) { return l - a * Math.max(-1, Math.min(k(n) - 3, Math.min(9 - k(n), 1))); };
        return '#' + [f(0), f(8), f(4)].map(function (x) { return ('0' + Math.round(x * 255).toString(16)).slice(-2); }).join('');
    }

    function spPaletteTab(ui, sstate, pane) {
        var graph = ui.editor.graph;
        var hues = [], grays = [], lights = [18, 28, 38, 50, 62, 74, 87];
        lights.forEach(function (l, r) {
            hues.push(spHsl(0, 0, r === 0 ? 0 : l));
            for (var h = 0; h < 15; h++) hues.push(spHsl(h * 24, r < 2 ? 70 : 78, l));
        });
        for (var g = 0; g <= 15; g++) grays.push(spHsl(0, 0, Math.round(g * 100 / 15)));
        var preset = ((window.ColorDialog && window.ColorDialog.prototype.presetColors) || []).map(function (c) { return '#' + String(c).replace(/^#/, ''); })
            .filter(function (c) { return /^#[0-9a-f]{6}$/i.test(c); });
        var sets = [hues, grays.concat(preset), spColors.slice()];
        var names = ['Colors', 'Grays and draw.io\'s presets', 'Mine (drop colors here)'];
        var page = Math.min(2, spView.pages.palette || 0);
        var all = sets[page];

        var wrap = spEl('div', 'sp-paged');
        var dots = spEl('div', 'sp-dots');
        var grid = spEl('div', 'sp-grid');
        grid.style.gridTemplateColumns = 'repeat(16,minmax(0,1fr))';
        grid.style.gap = '1px';
        wrap.appendChild(dots);
        wrap.appendChild(grid);
        pane.appendChild(wrap);
        names.forEach(function (n, i) {
            var dot = spEl('div', 'sp-dot' + (i === page ? ' sp-on' : ''));
            dot.title = n;
            dot.addEventListener('click', function () { spView.pages.palette = i; spSaveView(); spRefreshDeck(); });
            dots.appendChild(dot);
        });
        if (!all.length) grid.appendChild(spEl('div', 'sp-hint', 'No colors of your own yet: add one below, or drag any color here.'));
        all.forEach(function (color) {
            var c = spEl('div', 'sp-color');
            c.style.background = color;
            c.title = color + '\nClick: fill (line of connectors, text of labels) · Shift: line · Ctrl: text' + (page === 2 ? ' · right-click: remove' : '');
            c.addEventListener('click', function (e) {
                c.classList.remove('sp-pop'); void c.offsetWidth; c.classList.add('sp-pop');
                spApplyColor(graph, graph.getSelectionCells(), color, e.shiftKey ? 'stroke' : e.ctrlKey || e.metaKey ? 'font' : null);
            });
            if (page === 2) c.addEventListener('contextmenu', function (e) {
                e.preventDefault();
                spColors = spColors.filter(function (x) { return x !== color; });
                writeStored(SP_COLORS_KEY, spColors);
                spRefreshDeck();
            });
            spDraggable(c, ui, function () { return { t: 'color', color: color }; }, color);
            grid.appendChild(c);
        });

        function add(color) {
            color = String(color || '').trim();
            if (/^[0-9a-f]{6}$/i.test(color)) color = '#' + color;
            if (!/^#[0-9a-f]{6}$/i.test(color)) return false;
            color = color.toLowerCase();
            spColors = [color].concat(spColors.filter(function (c) { return c !== color; })).slice(0, 64);
            writeStored(SP_COLORS_KEY, spColors);
            spView.pages.palette = 2;
            spSaveView();
            spRefreshDeck();
            return true;
        }

        var bar = spEl('div', 'sp-addbar');
        var picker = spColorSwatch('+', '#3fb7f0', 'Pick a color to add', add);
        picker.style.width = '22px';
        picker.style.height = '18px';
        bar.appendChild(picker);
        var input = spEl('input', 'sp-text');
        input.placeholder = '#Add to palette   ⌥⇧Y';
        input.addEventListener('keydown', function (e) {
            if (e.key === 'Enter') { if (!add(input.value)) { bar.classList.add('sp-shake'); setTimeout(function () { bar.classList.remove('sp-shake'); }, 600); } }
            e.stopPropagation();
        });
        bar.appendChild(input);
        spDropTarget(bar, function (p) { return p.t === 'color'; }, function (p) { add(p.color); });
        spDropTarget(grid, function (p) { return p.t === 'color' && page === 2; }, function (p) { add(p.color); });
        pane.appendChild(bar);
    }

    /** A CSS picture of a fill style. */
    function spPatternCss(elm, val, color) {
        var c = color || 'currentColor', bg;
        switch (val) {
            case 'solid': bg = c; break;
            case 'hatch': case 'hachure': bg = 'repeating-linear-gradient(-45deg,' + c + ' 0 1.5px,transparent 1.5px 5px)'; break;
            case 'cross-hatch': bg = 'repeating-linear-gradient(-45deg,' + c + ' 0 1.2px,transparent 1.2px 5px),repeating-linear-gradient(45deg,' + c + ' 0 1.2px,transparent 1.2px 5px)'; break;
            case 'dots': bg = 'radial-gradient(' + c + ' 1.2px,transparent 1.7px) 0 0/5px 5px'; break;
            case 'dashed': bg = 'repeating-linear-gradient(-45deg,' + c + ' 0 1.5px,transparent 1.5px 5px),repeating-linear-gradient(45deg,transparent 0 3px,rgba(255,255,255,.9) 3px 5px)'; break;
            case 'zigzag': case 'zigzag-line': bg = 'linear-gradient(135deg,' + c + ' 25%,transparent 25%) -3px 0/6px 6px,linear-gradient(225deg,' + c + ' 25%,transparent 25%) -3px 0/6px 6px'; break;
            default: bg = 'linear-gradient(135deg,' + c + ',transparent)';
        }
        elm.style.background = bg;
    }

    function spPatternsTab(ui, sstate, pane) {
        var graph = ui.editor.graph, s = sstate.style || {};
        var sketch = s.sketch == 1;
        var list = ((sketch ? window.Editor.roughFillStyles : window.Editor.fillStyles) || []).filter(function (f) { return f && f.val; });
        var color = spHex(s.fillColor, '#6c8ebf');
        var grid = spEl('div', 'sp-grid');
        grid.style.gridTemplateColumns = 'repeat(4,minmax(0,1fr))';
        list.forEach(function (f) {
            var t = spEl('div', 'sp-tile');
            t.style.height = '30px';
            t.style.background = '#fff';
            var pic = spEl('div');
            pic.style.cssText = 'position:absolute;left:0;top:0;right:0;bottom:0;';
            spPatternCss(pic, f.val, color);
            t.appendChild(pic);
            var name = spEl('b', null, f.dispName || f.val);
            name.style.cssText = 'position:relative;font-size:9px;background:rgba(255,255,255,.85);color:#222;padding:0 3px;border-radius:3px;';
            t.appendChild(name);
            if ((s.fillStyle || 'auto') === f.val) t.style.boxShadow = '0 0 0 2px #3fb7f0';
            var keys = { fillStyle: f.val === 'auto' ? null : f.val };
            t.title = (f.dispName || f.val) + ' fill — click, or drag onto a cell or a slot';
            t.addEventListener('click', function () { spSetKeys(graph, graph.getSelectionCells(), keys); });
            spDraggable(t, ui, function () { return { t: 'patch', keys: keys }; }, f.dispName || f.val, function (dot) { spPatternCss(dot, f.val, color); });
            grid.appendChild(t);
        });
        pane.appendChild(grid);
        var row = spEl('div', 'sp-row');
        row.appendChild(spCheck('Sketch (hand-drawn: more patterns)', sketch, function (on) {
            spSetKeys(graph, graph.getSelectionCells(), on ? { sketch: '1', curveFitting: '1', jiggle: '2' } : { sketch: null, curveFitting: null, jiggle: null });
        }));
        pane.appendChild(row);
    }

    function spHistoryTab(ui, sstate, pane) {
        var graph = ui.editor.graph;
        spPaged(pane, 'history', spHistory, 24, 8, function (h, i) {
            var t = spEl('div', 'sp-tile');
            spPaint(t, graph, h.style, h.kind);
            t.appendChild(spEl('b', null, h.kind === 'edge' ? '' : String(i + 1)));
            t.title = h.kind + ' style ' + (i + 1) + '\n' + h.style + '\n\nClick to apply · drag onto a cell, the canvas or a slot';
            t.addEventListener('click', function () { spApplyPayload(ui, { t: 'style', style: h.style, kind: h.kind }, graph.getSelectionCells()); });
            spDraggable(t, ui, function () { return { t: 'style', style: h.style, kind: h.kind }; }, h.kind + ' style', function (dot) { spPaint(dot, graph, h.style, h.kind === 'edge' ? 'node' : h.kind); });
            return t;
        }, 'Styles cells are given show up here: click one to give it to the selection again.');
        if (spHistory.length) {
            var clear = spEl('button', 'sp-btn');
            clear.style.marginTop = '5px';
            clear.appendChild(spIcon('trash', 13));
            clear.appendChild(document.createTextNode('Clear history'));
            clear.addEventListener('click', function () { spHistory = []; writeStored(SP_HISTORY_KEY, spHistory); spRefreshDeck(); });
            pane.appendChild(clear);
        }
    }

    var SP_TAB_BUILDERS = { fills: spFillsTab, styles: spStylesTab, palette: spPaletteTab, patterns: spPatternsTab, history: spHistoryTab };

    // ---- the current selection --------------------------------------------------------------------------------------

    function spSelectionCard(ui, sstate, panel) {
        return spCard('selection', 'Current Selection', function (body) {
            var graph = ui.editor.graph, model = graph.getModel();
            var cells = graph.getSelectionCells();
            var tabs = spEl('div', 'sp-tabs');
            var ink = spEl('div', 'sp-ink');
            ink.style.width = '50%';
            tabs.appendChild(ink);
            var pane = spEl('div', 'sp-pane');
            body.appendChild(tabs);
            body.appendChild(pane);
            var which = spView.selTab === 'style' ? 'style' : 'selection';
            [['selection', 'Selection'], ['style', 'Style']].forEach(function (t, i) {
                var b = spEl('div', 'sp-tab' + (t[0] === which ? ' sp-on' : ''));
                b.appendChild(spEl('b', null, t[1]));
                b.addEventListener('click', function () { spView.selTab = t[0]; spSaveView(); ink.style.transform = 'translateX(' + i * 100 + '%)'; draw(t[0], true); });
                tabs.appendChild(b);
            });
            ink.style.transition = 'none';
            ink.style.transform = 'translateX(' + (which === 'style' ? 100 : 0) + '%)';
            setTimeout(function () { ink.style.transition = ''; }, 0);

            function draw(id, animate) {
                Array.prototype.forEach.call(tabs.querySelectorAll('.sp-tab'), function (b, i) { b.classList.toggle('sp-on', (i === 1) === (id === 'style')); });
                pane.innerHTML = '';
                pane.className = 'sp-pane' + (animate ? ' sp-in' : '');
                if (id === 'style') return drawStyle();
                drawStage();
            }

            function drawStyle() {
                var code = spEl('div', 'sp-code', cells.length === 1 ? (model.getStyle(cells[0]) || '(no style)').split(';').filter(Boolean).join(';\n') : cells.length + ' cells');
                pane.appendChild(code);
                var row = spEl('div', 'sp-row');
                var edit = spEl('button', 'sp-btn');
                edit.appendChild(spIcon('edit', 13));
                edit.appendChild(document.createTextNode('Edit Style (Ctrl+E)'));
                edit.addEventListener('click', function () { var a = ui.actions.get('editStyle'); if (a) a.funct(); });
                row.appendChild(edit);
                if (cells.length === 1) {
                    var copy = spEl('button', 'sp-btn');
                    copy.appendChild(spIcon('copy', 13));
                    copy.appendChild(document.createTextNode('Copy'));
                    copy.addEventListener('click', function () {
                        guard('stylePanel.copy', function () { navigator.clipboard.writeText(model.getStyle(cells[0]) || ''); });
                        copy.classList.add('sp-pop');
                    });
                    row.appendChild(copy);
                }
                pane.appendChild(row);
            }

            // The layout inspector: on the left a preview of the selection (connection points, faint arrows that nudge it)
            // with rulers whose ends are the label spacing; on the right what the cell is and its spacing, margins,
            // position and crop, every number draggable / scrollable / typeable; below, the preview's overlays.
            function drawStage() {
                var first = cells[0];
                var single = cells.length === 1 && model.isVertex(first) ? first : null;
                var cs = first ? (graph.getCurrentCellStyle(first) || {}) : {};
                function set(keys) { spSetKeys(graph, graph.getSelectionCells(), keys); }
                var base = num(cs, 'spacing', 2);
                function sideValue(key) { return base + num(cs, key, 0); }
                function setSide(key) { return function (v) { var k = {}; k[key] = v - base ? String(v - base) : null; set(k); }; }
                function setMargin(key) { return function (v) { var k = {}; k[key] = v ? String(v) : null; set(k); }; }
                var overlays = spView.selOverlays || (spView.selOverlays = { points: true });

                var layout = spEl('div', 'sp-layout');
                pane.appendChild(layout);
                var stage = spEl('div', 'sp-stage');
                var shot = spEl('div', 'sp-shot');
                var host = spEl('div', 'sp-host');
                var overlay = document.createElementNS(SVG_NS, 'svg');
                overlay.setAttribute('class', 'sp-overlay');
                stage.appendChild(shot);
                layout.appendChild(stage);

                // big faint arrows behind the shape: nudge the selection
                [['up', 0, -1, 'left:50%;top:2px;margin-left:-11px'], ['down', 0, 1, 'left:50%;bottom:2px;margin-left:-11px'],
                 ['left', -1, 0, 'left:2px;top:50%;margin-top:-11px'], ['right', 1, 0, 'right:2px;top:50%;margin-top:-11px']].forEach(function (n) {
                    var b = spEl('div', 'sp-nudge');
                    b.style.cssText += n[3];
                    b.appendChild(spIcon(n[0], 18));
                    b.title = 'Move ' + n[0] + ' by the grid size (Shift: 1px)';
                    b.addEventListener('click', function (e) {
                        var step = e.shiftKey ? 1 : graph.gridSize || 10;
                        graph.moveCells(graph.getSelectionCells(), n[1] * step, n[2] * step);
                    });
                    shot.appendChild(b);
                });
                shot.appendChild(host);
                shot.appendChild(overlay);

                // a read-only copy of the selection, fitted to the box
                var scratch = null, primary = null;
                guard('stylePanel.preview', function () {
                    scratch = new window.Graph(host, null, null, graph.getStylesheet());
                    installGridLayout(scratch);
                    scratch.setEnabled(false);
                    scratch.maxFitScale = 2;
                    if (typeof scratch.setTooltips === 'function') scratch.setTooltips(false);
                    var s = graph.view.scale, t = graph.view.translate;
                    var sm = scratch.getModel();
                    sm.beginUpdate();
                    try {
                        cells.slice(0, 50).forEach(function (cell) {
                            var st = graph.view.getState(cell);
                            if (!st) return;
                            var copy = model.cloneCell(cell, true);
                            var g = copy.geometry ? copy.geometry.clone() : new window.mxGeometry();
                            if (model.isEdge(cell)) {
                                var pts = (st.absolutePoints || []).filter(Boolean).map(function (p) { return new window.mxPoint(p.x / s - t.x, p.y / s - t.y); });
                                if (pts.length < 2) return;
                                g.sourcePoint = pts[0];
                                g.targetPoint = pts[pts.length - 1];
                                g.points = pts.slice(1, -1);
                                g.relative = true;
                            } else {
                                g.x = st.x / s - t.x;
                                g.y = st.y / s - t.y;
                                g.relative = false;
                            }
                            copy.setGeometry(g);
                            sm.add(scratch.getDefaultParent(), copy);
                            if (cell === first) primary = copy;
                        });
                    } finally {
                        sm.endUpdate();
                    }
                    panel.listeners.push({ destroy: function () { try { scratch.destroy(); } catch (e) { } } });
                    setTimeout(function () {
                        guard('stylePanel.fit', function () {
                            scratch.fit(10);
                            // fit() keeps the drawing at the top left: center it in the box
                            var b = scratch.getGraphBounds(), v = scratch.view;
                            if (b && b.width > 0) v.setTranslate(v.translate.x + ((host.clientWidth - b.width) / 2 - b.x) / v.scale,
                                v.translate.y + ((host.clientHeight - b.height) / 2 - b.y) / v.scale);
                        });
                        guard('stylePanel.overlay', drawOverlay);
                    }, 0);
                });

                /** The preview's overlays, in the scratch graph's coordinates: grid, stack margins, label spacing, connection points. */
                function drawOverlay() {
                    overlay.innerHTML = '';
                    var st = scratch && primary ? scratch.view.getState(primary) : null;
                    if (!st) return;
                    var sc = scratch.view.scale, svg = '';
                    var w = host.clientWidth, h = host.clientHeight;
                    if (overlays.grid) {
                        var step = Math.max(4, (graph.gridSize || 10) * sc);
                        var ox = (scratch.view.translate.x * sc) % step, oy = (scratch.view.translate.y * sc) % step;
                        for (var x = ox; x < w; x += step) svg += '<path d="M' + x + ' 0V' + h + '" stroke="rgba(128,128,128,.28)" stroke-width="1"/>';
                        for (var y = oy; y < h; y += step) svg += '<path d="M0 ' + y + 'H' + w + '" stroke="rgba(128,128,128,.28)" stroke-width="1"/>';
                    }
                    if (model.isVertex(first)) {
                        if (overlays.margins) {
                            var mt = num(cs, 'marginTop', 0) + (/swimlane|table/.test(cs.shape || '') ? num(cs, 'startSize', 0) : 0);
                            svg += '<rect x="' + (st.x + num(cs, 'marginLeft', 0) * sc) + '" y="' + (st.y + mt * sc) + '" width="' +
                                Math.max(0, st.width - (num(cs, 'marginLeft', 0) + num(cs, 'marginRight', 0)) * sc) + '" height="' +
                                Math.max(0, st.height - (mt + num(cs, 'marginBottom', 0)) * sc) + '" fill="rgba(240,140,0,.12)" stroke="#f08c00" stroke-dasharray="4 2"/>';
                        }
                        if (overlays.spacing) {
                            var l = sideValue('spacingLeft') * sc, r = sideValue('spacingRight') * sc, t = sideValue('spacingTop') * sc, b = sideValue('spacingBottom') * sc;
                            svg += '<rect x="' + (st.x + l) + '" y="' + (st.y + t) + '" width="' + Math.max(0, st.width - l - r) + '" height="' + Math.max(0, st.height - t - b) +
                                '" fill="rgba(67,160,71,.12)" stroke="#43a047" stroke-dasharray="2 2"/>';
                        }
                        if (overlays.points) {
                            (scratch.getAllConnectionConstraints(st, false) || []).forEach(function (c) {
                                var p = scratch.getConnectionPoint(st, c);
                                if (p) svg += '<path d="M' + (p.x - 3) + ' ' + (p.y - 3) + 'l6 6M' + (p.x + 3) + ' ' + (p.y - 3) + 'l-6 6" stroke="#3fb7f0" stroke-width="1.4"/>';
                            });
                        }
                    }
                    overlay.innerHTML = svg;
                }

                // the facts, on the right
                var info = spEl('div', 'sp-info');
                layout.appendChild(info);
                var kind = !first ? '' : model.isEdge(first) ? 'Edge' : cs.shape === 'image' || cs.image ? 'Image' : spKind(graph, first) === 'label' ? 'Label' :
                    model.getChildCount(first) > 0 || cs.container == 1 || cs.childLayout ? 'Container' : 'Node';
                var title = spEl('div', 'sp-info-title', cells.length > 1 ? cells.length + ' cells · ' + kind : kind);
                var label = first ? (graph.getLabel(first) || '').replace(/<[^>]*>/g, ' ').replace(/\s+/g, ' ').trim() : '';
                if (label) title.title = label;
                info.appendChild(title);
                function pretty(name) {
                    return String(name || '').split('.').pop().replace(/([a-z])([A-Z])/g, '$1 $2').replace(/[_-]+/g, ' ').replace(/\b\w/g, function (c) { return c.toUpperCase(); });
                }
                function line(key, content) {
                    var row = spEl('div', 'sp-line');
                    row.appendChild(spEl('span', 'sp-k', key));
                    if (typeof content === 'string') row.appendChild(document.createTextNode(content)); else row.appendChild(content);
                    info.appendChild(row);
                    return row;
                }
                line('Shape', pretty(model.isEdge(first) ? (cs.edgeStyle || 'straight') + (cs.curved == 1 ? ' (curved)' : '')
                    : /(^|;)text;/.test(model.getStyle(first) || '') ? 'text' : !cs.shape || cs.shape === 'label' || cs.shape === 'rectangle' ? (cs.rounded == 1 ? 'roundedRectangle' : 'rectangle') : cs.shape));
                function sides(marks, keys, value, commit, what) {
                    var box = spEl('span', 'sp-sides');
                    keys.forEach(function (k, i) {
                        var side = spEl('span', 'sp-side');
                        side.appendChild(spEl('i', null, marks[i]));
                        side.appendChild(spScrub(value(k), what + ' ' + k.replace(/^(spacing|margin)/, '').toLowerCase(), commit(k)));
                        box.appendChild(side);
                    });
                    return box;
                }
                var SIDE_KEYS = ['Top', 'Bottom', 'Left', 'Right'];
                line('Spacing', sides(['▲', '▼', '◀', '▶'], SIDE_KEYS.map(function (s) { return 'spacing' + s; }), sideValue, setSide, 'Label spacing'))
                    .title = 'Space between the shape\'s edge and its label (spacing ' + base + ' plus each side\'s own)';
                if (model.isVertex(first))
                    line('Margin', sides(['△', '▽', '◁', '▷'], SIDE_KEYS.map(function (s) { return 'margin' + s; }), function (k) { return num(cs, k, 0); }, setMargin, 'Margin'))
                        .title = 'Space between a container\'s edge and the shapes its stack layout places inside';
                var geom = first && model.getGeometry(first);
                var parent = first && model.getParent(first);
                var position = !geom ? '' : geom.relative ? 'Relative' : model.isVertex(parent)
                    ? 'In ' + (((graph.getLabel(parent) || '').replace(/<[^>]*>/g, ' ').trim()) || 'its container') : 'Absolute';
                if (geom && !geom.relative && model.isVertex(first)) position += '  ' + Math.round(geom.x) + ', ' + Math.round(geom.y);
                line('Position', position);
                var crop = spEl('span', cs.clipPath ? 'sp-link' : 'sp-dim', cs.clipPath ? String(cs.clipPath).replace(/^inset\((.*)\)$/, '$1') : 'None');
                if (kind === 'Image') {
                    crop.classList.add('sp-link');
                    crop.title = 'Crop the image';
                    crop.addEventListener('click', function () { var a = ui.actions.get('crop'); if (a) a.funct(); });
                }
                line('Crop', crop);

                var toggles = spEl('div', 'sp-tools sp-overlays');
                [['spacingBox', 'spacing', 'Show the label spacing'], ['grid', 'grid', 'Show the grid'],
                 ['stackLines', 'margins', 'Show the stack margins'], ['dice', 'points', 'Show the connection points']].forEach(function (o) {
                    var b = spEl('button', 'sp-tool' + (overlays[o[1]] ? ' sp-on' : ''));
                    b.type = 'button';
                    b.title = o[2];
                    b.appendChild(spIcon(o[0], 20));
                    b.addEventListener('click', function () {
                        overlays[o[1]] = !overlays[o[1]];
                        spSaveView();
                        b.classList.toggle('sp-on', !!overlays[o[1]]);
                        b.classList.remove('sp-pop'); void b.offsetWidth; b.classList.add('sp-pop');
                        guard('stylePanel.overlay', drawOverlay);
                    });
                    toggles.appendChild(b);
                });
                info.appendChild(toggles);

                if (!single) return;
                var geo = model.getGeometry(single);
                if (!geo) return;

                // the rulers: the size in the middle (drag the grip), the label spacing at the ends
                function ruler(horizontal) {
                    var r = spEl('div', 'sp-ruler ' + (horizontal ? 'sp-rw' : 'sp-rh'));
                    var ends = horizontal ? ['spacingLeft', 'spacingRight'] : ['spacingTop', 'spacingBottom'];
                    var mid = spEl('div', 'sp-rmid');
                    var text = spEl('span', null, Math.round(horizontal ? geo.width : geo.height) + 'px');
                    mid.appendChild(spEl('i'));
                    mid.appendChild(text);
                    mid.appendChild(spEl('i'));
                    var grip = spEl('div', 'sp-grip');
                    grip.title = 'Drag to change the ' + (horizontal ? 'width' : 'height') + ' (Alt: ignore the grid)';
                    mid.appendChild(grip);
                    r.appendChild(spScrub(sideValue(ends[0]), 'Label spacing ' + ends[0].substring(7).toLowerCase(), setSide(ends[0]), !horizontal));
                    r.appendChild(mid);
                    r.appendChild(spScrub(sideValue(ends[1]), 'Label spacing ' + ends[1].substring(7).toLowerCase(), setSide(ends[1]), !horizontal));
                    stage.appendChild(r);

                    var start = null;
                    grip.addEventListener('pointerdown', function (e) {
                        if (e.button !== 0) return;
                        start = { x: e.clientX, y: e.clientY, size: horizontal ? geo.width : geo.height, value: null };
                        grip.setPointerCapture(e.pointerId);
                        grip.classList.add('sp-live');
                        e.preventDefault();
                    });
                    grip.addEventListener('pointermove', function (e) {
                        if (!start) return;
                        var d = horizontal ? e.clientX - start.x : e.clientY - start.y;
                        var v = Math.max(4, start.size + d);
                        if (graph.isGridEnabled() && !e.altKey) v = Math.max(graph.gridSize, graph.snap(v));
                        start.value = v;
                        text.textContent = Math.round(v) + 'px';
                        shot.style.transform = horizontal ? 'scaleX(' + Math.max(0.2, Math.min(3, v / start.size)) + ')' : 'scaleY(' + Math.max(0.2, Math.min(3, v / start.size)) + ')';
                    });
                    function finish() {
                        if (!start) return;
                        var v = start.value;
                        start = null;
                        grip.classList.remove('sp-live');
                        if (v === null || v === (horizontal ? geo.width : geo.height)) { shot.style.transform = ''; return; }
                        var g = geo.clone();
                        if (horizontal) g.width = v; else g.height = v;
                        model.beginUpdate();
                        try { model.setGeometry(single, g); } finally { model.endUpdate(); }
                        spFlash(graph, [single]);
                    }
                    grip.addEventListener('pointerup', finish);
                    grip.addEventListener('pointercancel', finish);
                }
                ruler(true);
                ruler(false);
            }

            draw(which, false);
        }, {
            short: 'Selection',
            // folded: what is selected and its size
            compact: function (body) {
                var graph = ui.editor.graph, model = graph.getModel(), cells = graph.getSelectionCells();
                var line = spEl('div', 'sp-sel-line');
                var name = cells.length === 1 ? (graph.getLabel(cells[0]) || '').replace(/<[^>]*>/g, ' ').replace(/\s+/g, ' ').trim() || '(no label)' : cells.length + ' cells';
                line.appendChild(spEl('b', null, name));
                var geo = cells.length === 1 && model.isVertex(cells[0]) ? model.getGeometry(cells[0]) : null;
                var box = !geo && cells.length > 1 ? graph.getBoundingBoxFromGeometry(cells) : null;
                var size = geo || box;
                if (size) line.appendChild(spEl('span', null, Math.round(size.width) + ' × ' + Math.round(size.height) + ' px'));
                body.appendChild(line);
            }
        });
    }

    // ---- flags, label, layout ---------------------------------------------------------------------------------------

    function spFlagsCard(ui, sstate) {
        return spCard('flags', 'Flags', function (body) {
            var graph = ui.editor.graph, s = sstate.style || {};
            var vertices = (sstate.vertices || []).length > 0;
            function set(keys) { spSetKeys(graph, graph.getSelectionCells(), keys); }
            var flags = spEl('div', 'sp-flags');
            [
                ['noLine', 'No line', s.strokeColor === 'none', { strokeColor: 'none' }, { strokeColor: null }, true],
                ['noFill', 'No fill', s.fillColor === 'none', { fillColor: 'none' }, { fillColor: null }, vertices],
                ['noLabel', 'No label', s.noLabel == 1, { noLabel: '1' }, { noLabel: null }, true],
                ['rounded', 'Rounded', s.rounded == 1, { rounded: '1' }, { rounded: '0' }, true],
                ['dashBox', 'Dashed', s.dashed == 1, { dashed: '1' }, { dashed: null }, true],
                ['shadow', 'Shadow', s.shadow == 1, { shadow: '1' }, { shadow: null }, true],
                ['sketch', 'Sketch', s.sketch == 1, { sketch: '1', curveFitting: '1', jiggle: '2' }, { sketch: null, curveFitting: null, jiggle: null }, true],
                ['glass', 'Glass', s.glass == 1, { glass: '1' }, { glass: null }, vertices]
            ].forEach(function (f) {
                if (!f[5]) return;
                var b = spEl('div', 'sp-flag' + (f[2] ? ' sp-on' : ''));
                b.appendChild(spIcon(f[0], 18));
                b.appendChild(document.createTextNode(f[1]));
                b.title = f[1] + (f[2] ? ' (on)' : '');
                b.addEventListener('click', function () { b.classList.add('sp-pop'); set(f[2] ? f[4] : f[3]); });
                flags.appendChild(b);
            });
            body.appendChild(flags);

            body.appendChild(spEl('div', 'sp-h', 'Shadow'));
            var shadow = spEl('div', 'sp-checks sp-two');
            shadow.appendChild(spCheck('Shape', s.shadow == 1, function (on) { set({ shadow: on ? '1' : null }); }));
            shadow.appendChild(spCheck('Text', s.textShadow == 1, function (on) { set({ textShadow: on ? '1' : null }); }));
            body.appendChild(shadow);

            if (vertices) {
                body.appendChild(spEl('div', 'sp-h', s.image ? 'Image' : 'Resizing'));
                var res = spEl('div', 'sp-checks sp-two');
                res.appendChild(spCheck('Fixed aspect', s.aspect === 'fixed', function (on) { set({ aspect: on ? 'fixed' : null }); }, 'Keeps the proportions when resized'));
                if (s.image) res.appendChild(spCheck('Image keeps aspect', s.imageAspect != 0, function (on) { set({ imageAspect: on ? null : '0' }); }));
                res.appendChild(spCheck('Locked', s.locked == 1, function (on) { set({ locked: on ? '1' : null }); }, 'It can\'t be selected by clicking, moved or deleted'));
                body.appendChild(res);
            }
        }, {
            // folded: the same switches as checkboxes, saying what is there (Label, Fill, Edge) rather than what is not
            compact: function (body) {
                var graph = ui.editor.graph, s = sstate.style || {};
                var vertices = (sstate.vertices || []).length > 0;
                function set(keys) { spSetKeys(graph, graph.getSelectionCells(), keys); }
                function check(label, on, keys, offKeys, indent, title) {
                    var c = spCheck(label, on, function (v) { set(v ? keys : offKeys); }, title);
                    if (indent) c.classList.add('sp-indent');
                    return c;
                }
                var grid = spEl('div', 'sp-cchecks');
                var hasFill = vertices && s.fillColor !== 'none';
                [
                    check('Label', s.noLabel != 1, { noLabel: null }, { noLabel: '1' }),
                    check('Shadow', s.textShadow == 1, { textShadow: '1' }, { textShadow: null }, true, 'Text shadow'),
                    vertices && check('Fill', hasFill, { fillColor: spView.lastFill || 'default' }, { fillColor: 'none' }),
                    vertices && check('Gradient', hasFill && !!s.gradientColor && s.gradientColor !== 'none', { gradientColor: '#7ea6e0' }, { gradientColor: null }, true),
                    check('Shadow', s.shadow == 1, { shadow: '1' }, { shadow: null }, true, 'Shape shadow'),
                    check('Edge', s.strokeColor !== 'none', { strokeColor: null }, { strokeColor: 'none' }, false, 'The line around it'),
                    check('Rounded', s.rounded == 1, { rounded: '1' }, { rounded: '0' }),
                    check('Dashed', s.dashed == 1, { dashed: '1' }, { dashed: null }),
                    check('Sketch', s.sketch == 1, { sketch: '1', curveFitting: '1', jiggle: '2' }, { sketch: null, curveFitting: null, jiggle: null }),
                    vertices && check('Glass', s.glass == 1, { glass: '1' }, { glass: null })
                ].forEach(function (c) { if (c) grid.appendChild(c); });
                body.appendChild(grid);
            }
        });
    }

    function spLabelCard(ui, sstate) {
        return spCard('label', 'Label', function (body) {
            var graph = ui.editor.graph, s = sstate.style || {};
            var fs = parseInt(s.fontStyle || 0, 10) || 0;
            var mx = window.mxConstants;
            function set(keys) { spSetKeys(graph, graph.getSelectionCells(), keys); }
            function bit(b) {
                return function () { graph.getModel().beginUpdate(); try { graph.toggleCellStyleFlags(mx.STYLE_FONTSTYLE, b); } finally { graph.getModel().endUpdate(); } };
            }
            function styled(text, css) { var span = spEl('span', null, text); span.style.cssText = css; return span; }
            var checks = spEl('div', 'sp-checks sp-two');
            checks.appendChild(spCheck('Hide', s.noLabel == 1, function (on) { set({ noLabel: on ? '1' : null }); }));
            checks.appendChild(spCheck('Movable', s.movableLabel != 0, function (on) { set({ movableLabel: on ? null : '0' }); }));
            checks.appendChild(spCheck('Vertical', s.horizontal == 0, function (on) { set({ horizontal: on ? '0' : null }); }));
            checks.appendChild(spCheck(styled('Bold', 'font-weight:bold'), fs & 1, bit(1)));
            checks.appendChild(spCheck(styled('Italic', 'font-style:italic'), fs & 2, bit(2)));
            checks.appendChild(spCheck(styled('Underline', 'text-decoration:underline'), fs & 4, bit(4)));
            checks.appendChild(spCheck(styled('Strike', 'text-decoration:line-through'), fs & 8, bit(8)));
            checks.appendChild(spCheck('Wrap', s.whiteSpace === 'wrap', function (on) { set({ whiteSpace: on ? 'wrap' : null }); }));
            checks.appendChild(spCheck('Formatted', s.html == 1, function () { var a = ui.actions.get('formattedText'); if (a) a.funct(); }));
            body.appendChild(checks);

            var aligns = spEl('div', 'sp-aligns');
            function alignGrid(title, hKey, vKey, hVal, vVal, hs, vs) {
                var box = spEl('div');
                box.appendChild(spEl('div', 'sp-h', title));
                var grid = spEl('div', 'sp-align');
                vs.forEach(function (v) {
                    hs.forEach(function (h) {
                        var dot = spEl('i', h === hVal && v === vVal ? 'sp-on' : '');
                        dot.title = title + ': ' + v + ' ' + h;
                        dot.addEventListener('click', function () {
                            var keys = {};
                            keys[hKey] = h === 'center' ? null : h;
                            keys[vKey] = v === 'middle' ? null : v;
                            if (hKey === 'labelPosition') { keys.align = h === 'left' ? 'right' : h === 'right' ? 'left' : null; keys.verticalAlign = v === 'top' ? 'bottom' : v === 'bottom' ? 'top' : null; }
                            set(keys);
                        });
                        grid.appendChild(dot);
                    });
                });
                box.appendChild(grid);
                aligns.appendChild(box);
            }
            alignGrid('Align', 'align', 'verticalAlign', s.align || 'center', s.verticalAlign || 'middle', ['left', 'center', 'right'], ['top', 'middle', 'bottom']);
            alignGrid('Position', 'labelPosition', 'verticalLabelPosition', s.labelPosition || 'center', s.verticalLabelPosition || 'middle', ['left', 'center', 'right'], ['top', 'middle', 'bottom']);
            var font = spEl('div');
            font.appendChild(spEl('div', 'sp-h', 'Text'));
            var fr = spEl('div', 'sp-row');
            fr.appendChild(spColorSwatch('T', s.fontColor, 'Text color', function (v) { set({ fontColor: v }); }));
            var size = spEl('input', 'sp-text');
            size.type = 'number';
            size.min = '4';
            size.style.width = '42px';
            size.style.flex = '0 0 42px';
            size.value = s.fontSize || 12;
            size.title = 'Font size';
            size.addEventListener('change', function () { if (size.value) set({ fontSize: size.value }); });
            size.addEventListener('keydown', function (e) { e.stopPropagation(); });
            fr.appendChild(size);
            font.appendChild(fr);
            aligns.appendChild(font);
            body.appendChild(aligns);
        }, {
            compact: function (body) {
                var graph = ui.editor.graph, s = sstate.style || {};
                var fs = parseInt(s.fontStyle || 0, 10) || 0;
                function set(keys) { spSetKeys(graph, graph.getSelectionCells(), keys); }
                function bit(b) {
                    return function () { graph.getModel().beginUpdate(); try { graph.toggleCellStyleFlags(window.mxConstants.STYLE_FONTSTYLE, b); } finally { graph.getModel().endUpdate(); } };
                }
                var checks = spEl('div', 'sp-checks');
                checks.appendChild(spCheck('Shown', s.noLabel != 1, function (on) { set({ noLabel: on ? null : '1' }); }));
                checks.appendChild(spCheck('Bold', fs & 1, bit(1)));
                checks.appendChild(spCheck('Italic', fs & 2, bit(2)));
                checks.appendChild(spCheck('Wrap', s.whiteSpace === 'wrap', function (on) { set({ whiteSpace: on ? 'wrap' : null }); }));
                checks.appendChild(spCheck('Underline', fs & 4, bit(4)));
                checks.appendChild(spCheck('Vertical', s.horizontal == 0, function (on) { set({ horizontal: on ? '0' : null }); }));
                body.appendChild(checks);
            }
        });
    }

    function spLayoutCard(ui, sstate) {
        return spCard('layout', 'Layout', function (body) {
            var graph = ui.editor.graph, s = sstate.style || {};
            function set(keys) { spSetKeys(graph, graph.getSelectionCells(), keys); }
            var current = s.childLayout === 'stackLayout' ? (s.horizontalStack == 0 ? 'v' : 'h') : s.childLayout === 'treeLayout' ? 'tree' : s.childLayout === 'flowLayout' ? 'flow' : 'none';
            var h = spEl('div', 'sp-h', 'Child layout');
            h.title = 'Lays out the shapes inside it';
            body.appendChild(h);
            var radios = spEl('div', 'sp-checks sp-two');
            var group = 'sp-layout-' + Date.now();
            [['none', 'None', { childLayout: null, horizontalStack: null }],
             ['h', 'Stack →', { childLayout: 'stackLayout', horizontalStack: '1', resizeParent: '1', container: '1' }],
             ['v', 'Stack ↓', { childLayout: 'stackLayout', horizontalStack: '0', resizeParent: '1', container: '1' }],
             ['tree', 'Tree', { childLayout: 'treeLayout', horizontalStack: null, container: '1' }],
             ['flow', 'Flow', { childLayout: 'flowLayout', horizontalStack: null, container: '1' }]].forEach(function (o) {
                radios.appendChild(spRadio(group, o[1], current === o[0], function () { set(o[2]); }));
            });
            body.appendChild(radios);
            body.appendChild(spEl('div', 'sp-h', 'Auto-resize to fit children'));
            var checks = spEl('div', 'sp-checks sp-two');
            checks.appendChild(spCheck('Resize to fit', s.resizeParent != 0 && current !== 'none', function (on) { set({ resizeParent: on ? '1' : '0' }); }));
            checks.appendChild(spCheck('Only grow', s.resizeParentMax != 0 && current !== 'none', function (on) { set({ resizeParentMax: on ? null : '0' }); }));
            checks.appendChild(spCheck('Stretch last',s.resizeLast == 1, function (on) { set({ resizeLast: on ? '1' : null }); }));
            checks.appendChild(spCheck('Container', s.container == 1, function (on) { set({ container: on ? '1' : null }); }));
            body.appendChild(checks);
        }, {
            compact: function (body) {
                var graph = ui.editor.graph, s = sstate.style || {};
                function set(keys) { spSetKeys(graph, graph.getSelectionCells(), keys); }
                var current = s.childLayout === 'stackLayout' ? (s.horizontalStack == 0 ? 'v' : 'h') : s.childLayout || 'none';
                var row = spEl('div', 'sp-row');
                row.style.margin = '0';
                row.appendChild(spSelect([['none', 'No layout'], ['h', 'Stack →'], ['v', 'Stack ↓'], ['treeLayout', 'Tree'], ['flowLayout', 'Flow']], current, 'Child layout', function (v) {
                    set(v === 'none' ? { childLayout: null, horizontalStack: null }
                        : v === 'h' || v === 'v' ? { childLayout: 'stackLayout', horizontalStack: v === 'h' ? '1' : '0', resizeParent: '1', container: '1' }
                        : { childLayout: v, horizontalStack: null, container: '1' });
                }));
                row.appendChild(spCheck('Fit', s.resizeParent != 0 && current !== 'none', function (on) { set({ resizeParent: on ? '1' : '0' }); }, 'Resize to fit the children'));
                row.appendChild(spCheck('Container', s.container == 1, function (on) { set({ container: on ? '1' : null }); }));
                body.appendChild(row);
            }
        });
    }

    /** draw.io's own Style tab content, folded into a card (kept, not rebuilt, so its listeners stay). */
    function spNativeCard(nodes) {
        return spCard('native', 'draw.io', null, {
            folded: { get: function () { return !spView.nativeOpen; }, set: function (v) { spView.nativeOpen = !v; } },
            keep: function (body, folded) {
                if (!body._filled) {
                    body._filled = true;
                    body.classList.add('sp-native-body');
                    body.style.padding = '0';
                    var line = spEl('div', 'sp-folded-line', 'draw.io\'s own controls …');
                    line.style.padding = '4px 6px';
                    body.appendChild(line);
                    body._line = line;
                    // folding hides this wrapper, never the sections themselves: draw.io hides some on its own (an empty
                    // Line Jumps), and showing them all again would undo that
                    var inner = spEl('div', 'sp-native-inner');
                    nodes.forEach(function (n) { inner.appendChild(n); });
                    body.appendChild(inner);
                    body._inner = inner;
                }
                body._line.style.display = folded ? '' : 'none';
                body._inner.style.display = folded ? 'none' : '';
            }
        });
    }

    // ---- the toolbox (Arrange tab) ----------------------------------------------------------------------------------

    function spToolbox(ui, sstate) {
        var graph = ui.editor.graph, mx = window.mxConstants, s = sstate.style || {};
        var fs = parseInt(s.fontStyle || 0, 10) || 0;
        function sel() { return graph.getSelectionCells(); }
        function action(name) {
            return {
                run: function () { var a = ui.actions.get(name); if (a) a.funct(); },
                enabled: function () { var a = ui.actions.get(name); return !!a && a.isEnabled() !== false; }
            };
        }
        function keys(k, on) { return { run: function () { spSetKeys(graph, sel(), k); }, on: on }; }
        function flag(bit, command) {
            return {
                run: function () {
                    if (graph.isEditing()) document.execCommand(command, false, null);
                    else { graph.getModel().beginUpdate(); try { graph.toggleCellStyleFlags(mx.STYLE_FONTSTYLE, bit); } finally { graph.getModel().endUpdate(); } }
                },
                on: (fs & bit) !== 0
            };
        }
        function heading(level, size) {
            return {
                run: function () {
                    if (graph.isEditing()) document.execCommand('formatBlock', false, '<h' + level + '>');
                    else spUpdate(graph, sel(), function (c, st) {
                        st = window.mxUtils.setStyle(st, 'fontSize', size);
                        var f = (parseInt(graph.getCurrentCellStyle(c).fontStyle || 0, 10) || 0) | 1;
                        return window.mxUtils.setStyle(st, 'fontStyle', f);
                    });
                },
                on: !graph.isEditing() && String(s.fontSize) === String(size)
            };
        }
        function fn(f) { return { run: f }; }
        function toggle(key) { return { run: function () { graph.getModel().beginUpdate(); try { graph.toggleCellStyles(key, false, sel()); } finally { graph.getModel().endUpdate(); } }, on: s[key] == 1 }; }
        var edgeSel = (sstate.edges || []).length > 0;

        return [
            ['text', 'Text / Label', [
                ['bold', 'Bold', flag(1, 'bold')], ['italic', 'Italic', flag(2, 'italic')], ['underline', 'Underline', flag(4, 'underline')],
                ['strike', 'Strikethrough', flag(8, 'strikeThrough')], ['sup', 'Superscript (Ctrl+.)', action('superscript')], ['sub', 'Subscript (Ctrl+,)', action('subscript')],
                ['code', 'Formatted text (HTML)', action('formattedText')],
                ['h1', 'Heading 1', heading(1, 28)], ['h2', 'Heading 2', heading(2, 22)], ['h3', 'Heading 3', heading(3, 18)], ['h4', 'Heading 4', heading(4, 15)],
                ['fontDown', 'Smaller text (Ctrl+Shift+−)', action('decreaseFontSize')], ['fontUp', 'Bigger text (Ctrl+Shift+Plus)', action('increaseFontSize')],
                ['wrap', 'Word wrap', action('wordWrap')],
                ['alignL', 'Align left', keys({ align: 'left' }, s.align === 'left')], ['alignC', 'Center', keys({ align: null }, !s.align || s.align === 'center')],
                ['alignR', 'Align right', keys({ align: 'right' }, s.align === 'right')],
                ['justify', 'Justify (while editing)', fn(function () { if (graph.isEditing()) document.execCommand('justifyFull', false, null); else spToast(ui, 'Justify works while editing the text', 'warn'); })],
                ['noLabel', 'Hide the label', keys({ noLabel: s.noLabel == 1 ? null : '1' }, s.noLabel == 1)],
                ['clear', 'Clear formatting', action('removeFormat')]
            ]],
            ['line', 'Line / Edge', [
                ['straight', 'Straight', keys({ edgeStyle: 'none', curved: null, elbow: null }, edgeSel && (!s.edgeStyle || s.edgeStyle === 'none'))],
                ['ortho', 'Orthogonal', keys({ edgeStyle: 'orthogonalEdgeStyle', curved: null, elbow: null }, s.edgeStyle === 'orthogonalEdgeStyle' && s.curved != 1)],
                ['curved', 'Curved', keys({ edgeStyle: 'orthogonalEdgeStyle', curved: '1', elbow: null }, s.curved == 1)],
                ['elbowH', 'Elbow, horizontal', keys({ edgeStyle: 'elbowEdgeStyle', elbow: null, curved: null }, s.edgeStyle === 'elbowEdgeStyle' && s.elbow !== 'vertical')],
                ['elbowV', 'Elbow, vertical', keys({ edgeStyle: 'elbowEdgeStyle', elbow: 'vertical', curved: null }, s.edgeStyle === 'elbowEdgeStyle' && s.elbow === 'vertical')],
                ['entity', 'Entity relation', keys({ edgeStyle: 'entityRelationEdgeStyle', curved: null, elbow: null }, s.edgeStyle === 'entityRelationEdgeStyle')],
                ['waypoints', 'Clear waypoints', action('clearWaypoints')],
                ['solid', 'Solid', action('solid')], ['dashed', 'Dashed', action('dashed')], ['dotted', 'Dotted', action('dotted')],
                ['w1', 'Thin line', keys({ strokeWidth: null }, !s.strokeWidth || s.strokeWidth == 1)], ['w2', 'Medium line', keys({ strokeWidth: '2' }, s.strokeWidth == 2)],
                ['w4', 'Thick line', keys({ strokeWidth: '4' }, s.strokeWidth == 4)], ['noLine', 'No line', keys({ strokeColor: s.strokeColor === 'none' ? null : 'none' }, s.strokeColor === 'none')],
                ['arrNone', 'No arrows', keys({ startArrow: 'none', endArrow: 'none' }, edgeSel && s.endArrow === 'none' && (!s.startArrow || s.startArrow === 'none'))],
                ['arrEnd', 'Arrow at the end', keys({ startArrow: 'none', endArrow: 'classic' }, edgeSel && s.endArrow !== 'none' && (!s.startArrow || s.startArrow === 'none'))],
                ['arrBoth', 'Arrows at both ends', keys({ startArrow: 'classic', endArrow: 'classic' }, edgeSel && s.startArrow && s.startArrow !== 'none' && s.endArrow !== 'none')]
            ]],
            ['transform', 'Transform', [
                ['group', 'Group (Ctrl+G)', action('group')], ['ungroup', 'Ungroup (Ctrl+Shift+U)', action('ungroup')],
                ['flipH', 'Flip horizontally', toggle('flipH')], ['flipV', 'Flip vertically', toggle('flipV')],
                ['turn', 'Turn 90°', fn(function () { graph.turnShapes(sel()); })],
                ['front', 'To front (Ctrl+Shift+F)', action('toFront')], ['back', 'To back (Ctrl+Shift+B)', action('toBack')],
                ['dup', 'Duplicate (Ctrl+D)', action('duplicate')], ['lock', 'Lock / unlock', action('lockUnlock')], ['autosize', 'Autosize', action('autosize')],
                ['rounded', 'Rounded', toggle('rounded')], ['shadow', 'Shadow', toggle('shadow')], ['sketch', 'Sketch', toggle('sketch')], ['glass', 'Glass', toggle('glass')]
            ]],
            ['layout', 'Layout', [
                ['alL', 'Align left', action('alignCellsLeft')], ['alC', 'Align center', action('alignCellsCenter')], ['alR', 'Align right', action('alignCellsRight')],
                ['alT', 'Align top', action('alignCellsTop')], ['alM', 'Align middle', action('alignCellsMiddle')], ['alB', 'Align bottom', action('alignCellsBottom')],
                ['distH', 'Distribute horizontally', action('distributeHorizontal')], ['distV', 'Distribute vertically', action('distributeVertical')]
            ]],
            ['view', 'View', [
                ['zoomIn', 'Zoom in', action('zoomIn')], ['zoomOut', 'Zoom out', action('zoomOut')], ['fit', 'Fit the window', action('fitWindow')],
                ['actual', 'Reset the view', action('resetView')], ['grid', 'Grid', action('grid')], ['outline', 'Outline', action('outline')],
                ['layers', 'Layers', action('layers')], ['page', 'Page view', action('pageView')]
            ]]
        ];
    }

    var SP_SHAPES = [
        ['rounded=0;whiteSpace=wrap;html=1;', 120, 60, 'Rectangle'], ['rounded=1;whiteSpace=wrap;html=1;', 120, 60, 'Rounded rectangle'],
        ['ellipse;whiteSpace=wrap;html=1;', 120, 80, 'Ellipse'], ['ellipse;whiteSpace=wrap;html=1;aspect=fixed;', 80, 80, 'Circle'],
        ['whiteSpace=wrap;html=1;aspect=fixed;', 80, 80, 'Square'], ['rhombus;whiteSpace=wrap;html=1;', 80, 80, 'Diamond'],
        ['shape=hexagon;perimeter=hexagonPerimeter2;whiteSpace=wrap;html=1;fixedSize=1;', 120, 80, 'Hexagon'], ['triangle;whiteSpace=wrap;html=1;', 60, 80, 'Triangle'],
        ['shape=parallelogram;perimeter=parallelogramPerimeter;whiteSpace=wrap;html=1;fixedSize=1;', 120, 60, 'Parallelogram'],
        ['shape=trapezoid;perimeter=trapezoidPerimeter;whiteSpace=wrap;html=1;fixedSize=1;', 120, 60, 'Trapezoid'],
        ['shape=cylinder3;whiteSpace=wrap;html=1;boundedLbl=1;backgroundOutline=1;size=15;', 60, 80, 'Cylinder'],
        ['ellipse;shape=cloud;whiteSpace=wrap;html=1;', 120, 80, 'Cloud'], ['shape=document;whiteSpace=wrap;html=1;boundedLbl=1;', 120, 80, 'Document'],
        ['shape=process;whiteSpace=wrap;html=1;backgroundOutline=1;', 120, 60, 'Process'], ['shape=note;whiteSpace=wrap;html=1;backgroundOutline=1;darkOpacity=0.05;', 80, 100, 'Note'],
        ['shape=card;whiteSpace=wrap;html=1;', 80, 100, 'Card'], ['shape=step;perimeter=stepPerimeter;whiteSpace=wrap;html=1;fixedSize=1;', 120, 80, 'Step'],
        ['shape=callout;whiteSpace=wrap;html=1;perimeter=calloutPerimeter;', 120, 80, 'Callout'],
        ['shape=umlActor;verticalLabelPosition=bottom;verticalAlign=top;html=1;outlineConnect=0;', 30, 60, 'Actor'],
        ['text;html=1;align=center;verticalAlign=middle;whiteSpace=wrap;rounded=0;', 60, 30, 'Text']
    ];

    function spToolboxPanel(ui, sstate) {
        var root = spEl('div', 'sp-root');
        function tools(body, items) {
            var grid = spEl('div', 'sp-tools');
            items.forEach(function (t) {
                var spec = t[2];
                var b = spEl('button', 'sp-tool' + (spec.on ? ' sp-on' : ''));
                b.type = 'button';
                b.title = t[1];
                b.setAttribute('aria-label', t[1]);
                b.appendChild(spIcon(t[0], 18));
                if (spec.enabled && !guard('toolbox.enabled', spec.enabled)) b.disabled = true;
                b.addEventListener('mousedown', function (e) { e.preventDefault(); }); // keeps the text editor's selection
                b.addEventListener('click', function () {
                    b.classList.remove('sp-pop'); void b.offsetWidth; b.classList.add('sp-pop');
                    guard('toolbox.' + t[0], spec.run);
                });
                grid.appendChild(b);
            });
            body.appendChild(grid);
        }

        // folded, a group keeps its first two rows
        spToolbox(ui, sstate).forEach(function (group) {
            root.appendChild(spCard('tools-' + group[0], group[1], function (body) { tools(body, group[2]); }, {
                inkRail: group[0] === 'transform',
                compact: function (body) { tools(body, group[2].slice(0, 14)); }
            }));
        });

        function shapes(body, list) {
            var box = spEl('div', 'sp-shapes');
            list.forEach(function (sh) {
                var item = guard('toolbox.shape', function () {
                    return ui.sidebar.createVertexTemplate(sh[0], sh[1], sh[2], sh[3] === 'Text' ? 'Text' : '', sh[3], true, false, true);
                });
                if (item) box.appendChild(item);
            });
            body.appendChild(box);
        }

        if (ui.sidebar && typeof ui.sidebar.createVertexTemplate === 'function')
            root.appendChild(spCard('tools-shapes', 'Shapes', function (body) {
                shapes(body, SP_SHAPES);
                body.appendChild(spEl('div', 'sp-hint', 'Click to add, or drag onto the canvas (onto a shape to connect it).'));
            }, { compact: function (body) { shapes(body, SP_SHAPES.slice(0, 8)); } }));

        root.appendChild(spCard('tools-presets', 'Presets', function (body) {
            body.appendChild(spSlotBar(ui).root);
        }, { compact: function (body) { body.appendChild(spSlotBar(ui).root); } }));
        return root;
    }

    // ---- installing the panels --------------------------------------------------------------------------------------

    function buildStylePanel(panel) {
        var ui = panel.editorUi;
        var sstate = ui.getSelectionState() || {};
        var root = spEl('div', 'sp-root');
        root.appendChild(spSlotsCard(ui));
        root.appendChild(spDeckCard(ui, sstate));
        root.appendChild(spSelectionCard(ui, sstate, panel));
        root.appendChild(spFlagsCard(ui, sstate));
        if (sstate.containsLabel || (sstate.cells || []).some(function (c) { return !ui.editor.graph.getModel().isEdge(c) || ui.editor.graph.getLabel(c); }))
            root.appendChild(spLabelCard(ui, sstate));
        if ((sstate.vertices || []).length > 0) root.appendChild(spLayoutCard(ui, sstate));
        return root;
    }

    function installStylePanels(ui) {
        if (options.stylePanels === false) return;
        installStylePanelCss();
        spCurrentUi = ui;

        var StyleFormatPanel = window.StyleFormatPanel;
        if (!StyleFormatPanel || !StyleFormatPanel.prototype.init) throw new Error('StyleFormatPanel.prototype.init not found');
        var init = StyleFormatPanel.prototype.init;
        StyleFormatPanel.prototype.init = function () {
            init.apply(this, arguments);
            var panel = this;
            guard('stylePanel', function () {
                var sstate = panel.editorUi.getSelectionState();
                if (!sstate || !sstate.cells || !sstate.cells.length) return;
                // draw.io's own sections go into a folded card; Silo's Properties stays where it is, last
                var natives = Array.prototype.filter.call(panel.container.childNodes, function (n) {
                    return n.nodeType === 1 && !n.classList.contains('silo-props-root');
                });
                natives.forEach(function (n) { n.remove(); });
                var root = buildStylePanel(panel);
                if (natives.length) root.appendChild(spNativeCard(natives));
                panel.container.insertBefore(root, panel.container.firstChild);
            });
        };

        var ArrangePanel = window.ArrangePanel;
        if (ArrangePanel && ArrangePanel.prototype.init) {
            var arrangeInit = ArrangePanel.prototype.init;
            ArrangePanel.prototype.init = function () {
                arrangeInit.apply(this, arguments);
                var panel = this;
                guard('toolbox', function () {
                    var sstate = panel.editorUi.getSelectionState() || {};
                    panel.container.insertBefore(spToolboxPanel(panel.editorUi, sstate), panel.container.firstChild);
                });
            };
        }

        // nothing selected: the slots above the default style (to store it, and to make a slot the default)
        var DiagramStylePanel = window.DiagramStylePanel;
        if (DiagramStylePanel && DiagramStylePanel.prototype.init) {
            var styleInit = DiagramStylePanel.prototype.init;
            DiagramStylePanel.prototype.init = function () {
                styleInit.apply(this, arguments);
                var panel = this;
                guard('stylePanel.slots', function () {
                    var root = spEl('div', 'sp-root');
                    root.appendChild(spSlotsCard(panel.editorUi));
                    panel.container.insertBefore(root, panel.container.firstChild);
                });
            };
        }

        var graph = ui.editor.graph;

        // A checkbox, list or color the panels leave focused would keep draw.io from taking Ctrl (it only catches the native
        // copy / paste when the focus is not in an input): once one is used, the focus goes back to the canvas.
        document.addEventListener('change', function (e) {
            var t = e.target;
            if (!t || !t.closest || !t.closest('.sp-root')) return;
            if (t.tagName !== 'SELECT' && !(t.tagName === 'INPUT' && /^(checkbox|radio|color|range|number)$/i.test(t.type))) return;
            setTimeout(function () {
                var active = document.activeElement;
                if (active && active !== t && active !== document.body) return;
                if (t.blur) t.blur();
                if (!graph.isEditing() && graph.container) graph.container.focus({ preventScroll: true });
            }, 0);
        }, true);

        guard('stylePanel.history', function () { installStyleHistory(graph); });
        guard('stylePanel.canvasDrop', function () { installCanvasDrop(ui); });
        if (options.styleSlotKeys !== false) guard('stylePanel.keys', function () { installStyleKeys(ui); });
        if (spSlots.defaultSlot && spSlots.items[spSlots.defaultSlot]) guard('stylePanel.default', function () { spMakeDefault(ui, spSlots.defaultSlot, true); });
        if (ui.format && typeof ui.format.refresh === 'function') ui.format.refresh();
    }

    // ---- operations the host can call ----------------------------------------------------------------------------

    var operations = {
        ping: function () {
            return { pong: true };
        },

        setMenu: function (msg) {
            state.menu = msg.items || [];
            return { count: state.menu.length };
        },

        setContextItems: function (msg) {
            state.contextItems = msg.items || [];
            return { count: state.contextItems.length };
        },

        setPalettes: function (msg) {
            state.palettes = msg.palettes || [];
            applyPalettes();
            return { count: state.palettes.length };
        },

        addStencil: function (msg) {
            var xml = new DOMParser().parseFromString(msg.xml, 'text/xml').documentElement;
            window.mxStencilRegistry.addStencil(msg.name, new window.mxStencil(xml));
            return { name: msg.name };
        },

        customProperties: function (msg) {
            var shape = window.mxCellRenderer.defaultShapes[msg.shape];
            if (!shape) throw new Error('Unknown shape: ' + msg.shape);
            shape.prototype.customProperties = msg.properties;
            return { shape: msg.shape, count: (msg.properties || []).length };
        },

        selectCell: function (msg) {
            var cell = findCell(msg.id);
            if (!cell) throw new Error('No cell with id ' + msg.id);
            state.graph.setSelectionCell(cell);
            state.graph.scrollCellToVisible(cell, true);
            return { id: msg.id };
        },

        scrollToCell: function (msg) {
            var cell = findCell(msg.id);
            if (!cell) throw new Error('No cell with id ' + msg.id);
            state.graph.scrollCellToVisible(cell, true);
            return { id: msg.id };
        },

        setCellAttribute: function (msg) {
            var cell = findCell(msg.id);
            if (!cell) throw new Error('No cell with id ' + msg.id);
            state.graph.setAttributeForCell(cell, msg.key, msg.value === null || msg.value === undefined ? null : String(msg.value));
            return { id: msg.id, key: msg.key };
        },

        getSelection: function () {
            return { cells: state.graph.getSelectionCells().map(cellInfo) };
        },

        /**
         * Sets style keys ({ key: value, or null to remove }) on the selected cells as one undoable edit. While a label is
         * being edited, fontFamily / fontSize / fontColor go to the selected text instead (as draw.io's own Text panel does).
         */
        setSelectionStyle: function (msg) {
            var graph = state.graph, keys = msg.keys || {};
            if (graph.isEditing() && graph.cellEditor.isContentEditing && graph.cellEditor.isContentEditing()) {
                var editor = graph.cellEditor.textarea;
                if (editor) editor.focus();
                if (keys.fontFamily) document.execCommand('fontName', false, keys.fontFamily);
                if (keys.fontColor) document.execCommand('foreColor', false, keys.fontColor);
                return { editing: true };
            }
            if (graph.isEditing()) graph.stopEditing(false);
            var cells = graph.getSelectionCells();
            graph.getModel().beginUpdate();
            try {
                for (var key in keys) graph.setCellStyles(key, keys[key] === null || keys[key] === '' ? null : String(keys[key]), cells);
            } finally {
                graph.getModel().endUpdate();
            }
            return { count: cells.length };
        },

        /** Every cell carrying silo-* binding attributes: [{ id, attributes: { 'silo-label': ..., ... } }]. */
        bindingCells: function () {
            var model = state.graph.getModel();
            var cells = [];
            for (var id in model.cells) {
                var cell = model.cells[id];
                if (!hasSiloData(cell)) continue;
                var attributes = {};
                for (var i = 0; i < cell.value.attributes.length; i++) {
                    var a = cell.value.attributes[i];
                    if (/^silo[-_]/i.test(a.nodeName)) attributes[a.nodeName] = a.nodeValue;
                }
                cells.push({ id: cell.id, attributes: attributes });
            }
            return { cells: cells };
        },

        /**
         * Puts evaluated binding values into cells IN PLACE: [{ id, label?, tooltip?, style?: { key: value }, attributes?: { name: value } }]. The cells are
         * changed directly and redrawn, outside the undoable model, so the selection, the undo history and any open
         * in-place editor are left alone and no autosave is triggered. A cell being edited is skipped.
         */
        applyBindings: function (msg) {
            var graph = state.graph;
            var model = graph.getModel();
            var editing = graph.isEditing() ? graph.cellEditor.getEditingCell() : null;
            var changed = 0;

            (msg.cells || []).forEach(function (c) {
                var cell = model.getCell(c.id);
                if (!cell || cell === editing || !cell.value || !cell.value.setAttribute) return;
                var dirty = false;

                if (c.label !== undefined && c.label !== null && cell.value.getAttribute('label') !== c.label) {
                    cell.value.setAttribute('label', c.label);
                    dirty = true;
                }

                if (c.tooltip !== undefined && c.tooltip !== null && cell.value.getAttribute('tooltip') !== c.tooltip) {
                    cell.value.setAttribute('tooltip', c.tooltip);
                    dirty = true;
                }

                // silo-attr.<name>: plain attributes (draw.io's own %name% placeholders read them)
                if (c.attributes) {
                    for (var name in c.attributes) {
                        if (/^silo[-_]/i.test(name) || name === 'id') continue;
                        if (cell.value.getAttribute(name) !== c.attributes[name]) {
                            cell.value.setAttribute(name, c.attributes[name]);
                            dirty = true;
                        }
                    }
                }

                if (c.style) {
                    var style = cell.style || '';
                    for (var key in c.style) style = window.mxUtils.setStyle(style, key, c.style[key]);
                    if (style !== (cell.style || '')) {
                        cell.style = style;
                        dirty = true;
                    }
                }

                if (dirty) {
                    graph.refresh(cell);
                    changed++;
                }
            });

            return { changed: changed };
        },

        /**
         * The data-bound nodes (cells with silo-node) and their cells, for DrawioView.Bound.cs: { nodes: [{ owner, cells }] }.
         * cells are the node's descendants plus every cell it made (silo-bound-of = the node's id) and theirs. Each cell:
         * { id, parent, edge, source, target, style, label, attributes, geometry: { x, y, width, height }, collapsed, visible,
         * order (index among its parent's children) }. msg.owners limits the answer to those nodes.
         */
        boundCells: function (msg) {
            var graph = state.graph;
            var model = graph.getModel();
            var wanted = msg.owners ? {} : null;
            (msg.owners || []).forEach(function (id) { wanted[id] = true; });

            function describe(cell) {
                var attributes = {};
                var value = cell.value;
                if (value && value.attributes)
                    for (var i = 0; i < value.attributes.length; i++) attributes[value.attributes[i].nodeName] = value.attributes[i].nodeValue;

                var parent = model.getParent(cell);
                var source = model.getTerminal(cell, true), target = model.getTerminal(cell, false);
                var g = model.getGeometry(cell);
                return {
                    id: cell.id,
                    parent: parent ? parent.id : null,
                    edge: model.isEdge(cell),
                    source: source ? source.id : null,
                    target: target ? target.id : null,
                    style: cell.style || '',
                    label: value && value.getAttribute ? value.getAttribute('label') : (value == null ? '' : String(value)),
                    attributes: attributes,
                    geometry: g && !model.isEdge(cell) ? { x: g.x, y: g.y, width: g.width, height: g.height } : null,
                    collapsed: model.isCollapsed(cell),
                    visible: model.isVisible(cell),
                    order: parent ? parent.getIndex(cell) : 0
                };
            }

            var owners = [], made = {};
            for (var id in model.cells) {
                var cell = model.cells[id];
                var kind = getAttribute(cell, 'silo-node');
                if (kind && (!wanted || wanted[cell.id])) owners.push(cell);
                var of = getAttribute(cell, 'silo-bound-of');
                if (of) (made[of] = made[of] || []).push(cell);
            }

            return {
                nodes: owners.map(function (owner) {
                    var seen = {}, cells = [];
                    var stack = model.getChildCells(owner).concat(made[owner.id] || []);
                    while (stack.length) {
                        var c = stack.pop();
                        if (seen[c.id] || c === owner) continue;
                        seen[c.id] = true;
                        cells.push(describe(c));
                        for (var i = 0; i < model.getChildCount(c); i++) stack.push(model.getChildAt(c, i));
                    }
                    return { owner: describe(owner), cells: cells };
                })
            };
        },

        /**
         * Adds, updates and removes cells IN PLACE, for content sources that grow while they are shown
         * (DrawioView.PluginApplyEditsAsync): { remove: [id], cells: [{ id, edge?, label?, tooltip?, link?, style?,
         * styleEntries?: { key: value|null }, x?, y?, width?, height?, source?, target?, parent?, index?, collapsed?, visible?, labelAt?,
         * attributes?: { name: value|null } }] }. index places the cell at that position among its parent's children (stack and
         * table layouts order rows by it); collapsed / visible set draw.io's fold state and visibility.
         * The entries of cells run IN ORDER; an entry { id, remove: true } removes that cell there (the older remove array runs
         * first, before every entry). An entry with add: true creates the cell when it does not exist yet, with an object value
         * (so it can carry attributes); an entry without it only changes an existing cell (style replaces the whole style,
         * styleEntries change single entries) and is skipped when the cell is gone. Removing a vertex removes its connectors too. It is one model update, and the undo entry it makes is taken off again so the person's undo history
         * keeps only their own edits (VERIFY on a draw.io bump: ui.editor.undoManager is an mxUndoManager with history /
         * indexOfNextAdd). A cell being edited is left alone.
         */
        upsertCells: function (msg) {
            var graph = state.graph;
            var model = graph.getModel();
            var parent = graph.getDefaultParent();
            var editing = graph.isEditing() ? graph.cellEditor.getEditingCell() : null;
            var undo = state.ui.editor ? state.ui.editor.undoManager : null;
            var lastEdit = undo && undo.history && undo.history.length ? undo.history[undo.history.length - 1] : null;
            var result = { added: 0, updated: 0, removed: 0, skipped: [], missingTerminals: [] };

            // Through the model, not graph.removeCells: that one silently keeps cells styled deletable=0, which is every
            // generated cell of a locked layer. The cell goes with what it holds and every connector at either.
            function removeCell(id) {
                var cell = model.getCell(id);
                if (!cell || cell === editing) return;

                var doomed = [cell];
                var stack = [cell];
                while (stack.length) {
                    var c = stack.pop();
                    for (var i = 0; i < model.getChildCount(c); i++) stack.push(model.getChildAt(c, i));
                    var edges = model.getEdges(c) || [];
                    for (var j = 0; j < edges.length; j++) if (doomed.indexOf(edges[j]) < 0) doomed.push(edges[j]);
                }

                doomed.forEach(function (d) { if (model.contains(d)) model.remove(d); });
                result.removed++;
            }

            function newValue(label) {
                var value = window.mxUtils.createXmlDocument().createElement('object');
                value.setAttribute('label', label === null || label === undefined ? '' : String(label));
                return value;
            }

            function writeValue(value, c) {
                if (c.label !== undefined && c.label !== null) value.setAttribute('label', c.label);
                if (c.tooltip !== undefined && c.tooltip !== null) value.setAttribute('tooltip', c.tooltip);
                if (c.link !== undefined && c.link !== null) value.setAttribute('link', c.link);
                if (c.attributes) {
                    for (var name in c.attributes) {
                        var v = c.attributes[name];
                        if (v === null || v === undefined) value.removeAttribute(name);
                        else value.setAttribute(name, String(v));
                    }
                }
            }

            function connect(cell, c) {
                var source = c.source ? model.getCell(c.source) : null;
                var target = c.target ? model.getCell(c.target) : null;
                if (source && model.getTerminal(cell, true) !== source) model.setTerminal(cell, source, true);
                if (target && model.getTerminal(cell, false) !== target) model.setTerminal(cell, target, false);
                if ((c.source && !source) || (c.target && !target)) result.missingTerminals.push(c.id);
            }

            state.applying = true; // the change below is Silo's, not the person's (see installGeneratedWatch)
            model.beginUpdate();
            try {
                (msg.remove || []).forEach(removeCell);

                (msg.cells || []).forEach(function (c) {
                    if (c.remove) {
                        removeCell(c.id);
                        return;
                    }

                    var cell = model.getCell(c.id);
                    if (cell && cell === editing) return;

                    if (!cell) {
                        // an update of a cell that is gone (removed earlier) must not bring it back as a default box
                        if (!c.add) {
                            result.skipped.push(c.id);
                            return;
                        }

                        var value = newValue(c.label);
                        writeValue(value, c);

                        var geometry;
                        if (c.edge) {
                            geometry = new window.mxGeometry();
                            geometry.relative = true;
                            if (typeof c.labelAt === 'number') geometry.x = c.labelAt;
                        } else {
                            geometry = new window.mxGeometry(c.x || 0, c.y || 0, c.width || 120, c.height || 60);
                        }

                        cell = new window.mxCell(value, geometry, c.style || '');
                        cell.setId(String(c.id));
                        if (c.edge) cell.setEdge(true);
                        else cell.setVertex(true);
                        if (c.collapsed === true) cell.collapsed = true;
                        if (c.visible === false) cell.visible = false;

                        var into = c.parent ? model.getCell(c.parent) || parent : parent;
                        if (typeof c.index === 'number') model.add(into, cell, Math.min(c.index, model.getChildCount(into)));
                        else model.add(into, cell);
                        if (c.edge) connect(cell, c);
                        result.added++;
                        return;
                    }

                    var touchesValue = (c.label !== undefined && c.label !== null) || (c.tooltip !== undefined && c.tooltip !== null) ||
                        (c.link !== undefined && c.link !== null) || !!c.attributes;
                    if (touchesValue) {
                        var current = cell.value;
                        var next = current && current.cloneNode && current.setAttribute ? current.cloneNode(true) : newValue(current);
                        // an add is the whole cell: bindings it no longer has go (an update only changes what it names)
                        if (c.add && c.attributes && next.attributes) {
                            for (var a = next.attributes.length - 1; a >= 0; a--) {
                                var attr = next.attributes[a].nodeName;
                                if (/^silo[-_]/i.test(attr) && !(attr in c.attributes)) next.removeAttribute(attr);
                            }
                        }
                        writeValue(next, c);
                        model.setValue(cell, next);
                    }

                    if (typeof c.style === 'string' && c.style !== (cell.style || '')) model.setStyle(cell, c.style);

                    if (c.styleEntries) {
                        var style = cell.style || '';
                        for (var key in c.styleEntries) {
                            var entry = c.styleEntries[key];
                            style = window.mxUtils.setStyle(style, key, entry === undefined ? null : entry);
                        }
                        if (style !== (cell.style || '')) model.setStyle(cell, style);
                    }

                    if (typeof c.index === 'number') {
                        var owner = model.getParent(cell);
                        var at = Math.min(c.index, model.getChildCount(owner) - 1);
                        if (owner && owner.getIndex(cell) !== at) model.add(owner, cell, at);
                    }

                    if (typeof c.collapsed === 'boolean' && model.isCollapsed(cell) !== c.collapsed) model.setCollapsed(cell, c.collapsed);
                    if (typeof c.visible === 'boolean' && model.isVisible(cell) !== c.visible) model.setVisible(cell, c.visible);

                    if (model.isEdge(cell)) {
                        connect(cell, c);
                    } else if (c.x != null || c.y != null || c.width != null || c.height != null) {
                        var g = cell.geometry ? cell.geometry.clone() : new window.mxGeometry();
                        if (c.x != null) g.x = c.x;
                        if (c.y != null) g.y = c.y;
                        if (c.width != null) g.width = c.width;
                        if (c.height != null) g.height = c.height;
                        model.setGeometry(cell, g);
                    }

                    result.updated++;
                });
            } finally {
                try { model.endUpdate(); } finally { state.applying = false; }
            }

            guard('upsertCells.undo', function () {
                if (undo && undo.history && undo.history.length && undo.history[undo.history.length - 1] !== lastEdit) {
                    undo.history.pop();
                    undo.indexOfNextAdd = undo.history.length;
                }
            });

            return result;
        }
    };

    // ---- a Format panel that can be resized --------------------------------------------------------------------------
    // draw.io gives the Format panel (the right-hand sidebar) one width and no splitter. A thin handle on its left edge
    // lets the width change; it is kept in localStorage. Two layouts exist:
    //   grid layout (current draw.io): the panel is a CSS grid column and its width comes from the stylesheet (240px);
    //     EditorUi.refresh clears any inline width and ui.formatWidth is only an on/off flag (0 = hidden). The plugin puts the
    //     inline width back after every refresh.
    //   absolute layout (older draw.io): EditorUi.refresh lays the panel out from ui.formatWidth.
    // The handle is fixed-positioned on the page, not a child of the panel: the Format panel empties its container when it
    // refreshes. draw.io internals used (VERIFY on a version change): ui.formatContainer, ui.formatWidth, ui.refresh,
    // ui.format.refresh, ui.editor.graph.sizeDidChange.

    var FORMAT_WIDTH_KEY = 'silo.formatWidth';
    var FORMAT_WIDTH_MIN = 200;

    function installFormatResizer(ui) {
        var container = ui.formatContainer;
        if (!container || !container.parentNode || typeof ui.refresh !== 'function') throw new Error('ui.formatContainer or ui.refresh not found');

        var defaultWidth = 240;
        var width = 0;                     // 0 = the panel's own width
        var isGrid = window.getComputedStyle(container.parentNode).display === 'grid';

        function clamp(w) {
            var max = Math.max(FORMAT_WIDTH_MIN, Math.floor(window.innerWidth * 0.6));
            return Math.max(FORMAT_WIDTH_MIN, Math.min(max, Math.round(w)));
        }

        function isOn() { return ui.format != null && (typeof ui.formatWidth !== 'number' || ui.formatWidth > 0); }

        // puts the wanted width on the panel (draw.io's refresh has just reset it)
        function apply() {
            if (!width || !isOn()) return false;
            if (isGrid) {
                var text = width + 'px';
                if (container.style.width === text) return false;
                container.style.width = text;
                return true;
            }

            if (ui.formatWidth === width) return false;
            ui.formatWidth = width;
            return true;
        }

        // draw.io's own sections are laid out for its 240px panel: in a wider panel they keep a readable width, centered
        if (!document.getElementById('silo-format-resizer-css')) {
            var css = document.createElement('style');
            css.id = 'silo-format-resizer-css';
            css.textContent = '.geFormatContainer .geFormatSection:not(.silo-props-root){max-width:264px;margin-left:auto!important;margin-right:auto!important;}';
            document.head.appendChild(css);
        }

        var handle = document.createElement('div');
        handle.className = 'silo-format-resizer';
        handle.title = 'Drag to resize the panel; double-click for the usual width';
        handle.style.cssText = 'position:fixed;width:7px;cursor:ew-resize;z-index:2147483000;background:transparent;touch-action:none;display:none;';
        document.body.appendChild(handle);

        function place() {
            var box = container.getBoundingClientRect();
            var shown = container.style.display !== 'none' && box.width > 20 && box.height > 0;
            handle.style.display = shown ? 'block' : 'none';
            if (!shown) return;
            handle.style.left = (box.left - 3) + 'px';
            handle.style.top = box.top + 'px';
            handle.style.height = box.height + 'px';
        }

        function sizeChanged() {
            var graph = ui.editor && ui.editor.graph;
            if (graph && typeof graph.sizeDidChange === 'function') graph.sizeDidChange();
        }

        var refresh = ui.refresh;
        var inRefresh = false;
        ui.refresh = function () {
            var result = refresh.apply(this, arguments);
            if (!inRefresh && apply()) {
                inRefresh = true;
                try { if (!isGrid) refresh.apply(this, arguments); else sizeChanged(); } finally { inRefresh = false; }
            }
            place();
            return result;
        };

        function setWidth(w, rebuild) {
            width = w ? clamp(w) : 0;
            if (!width && isGrid) container.style.width = '';
            if (!width && !isGrid) ui.formatWidth = defaultWidth;
            ui.refresh(true);
            place();
            if (rebuild && ui.format && typeof ui.format.refresh === 'function') ui.format.refresh();
        }

        if (typeof ResizeObserver === 'function') new ResizeObserver(place).observe(container);
        window.addEventListener('resize', function () { place(); });

        var dragging = false;
        var frame = 0;
        var wanted = 0;

        function shade(on) { handle.style.background = on ? 'rgba(128,128,128,0.45)' : 'transparent'; }

        handle.addEventListener('mouseenter', function () { shade(true); });
        handle.addEventListener('mouseleave', function () { if (!dragging) shade(false); });
        handle.addEventListener('pointerdown', function (e) {
            if (e.button !== 0) return;
            dragging = true;
            shade(true);
            try { handle.setPointerCapture(e.pointerId); } catch (x) { /* the drag still works while the pointer stays over the handle */ }
            e.preventDefault();
        });
        handle.addEventListener('pointermove', function (e) {
            if (!dragging) return;
            // the panel runs to the right edge of the page: its width is what is between the pointer and that edge
            wanted = container.getBoundingClientRect().right - e.clientX;
            if (!frame) frame = requestAnimationFrame(function () { frame = 0; setWidth(wanted, false); });
        });
        function finish(e) {
            if (!dragging) return;
            dragging = false;
            shade(false);
            try { handle.releasePointerCapture(e.pointerId); } catch (x) { }
            if (frame) { cancelAnimationFrame(frame); frame = 0; setWidth(wanted, false); }
            writeStored(FORMAT_WIDTH_KEY, width);
            setWidth(width, true);
        }
        handle.addEventListener('pointerup', finish);
        handle.addEventListener('pointercancel', finish);
        handle.addEventListener('dblclick', function () {
            writeStored(FORMAT_WIDTH_KEY, null);
            setWidth(0, true);
        });

        var kept = readStored(FORMAT_WIDTH_KEY, null);
        if (typeof kept === 'number' && kept > 0) setWidth(kept, true);
        else place();
    }

    function receive(msg) {
        var answer = { requestId: msg.requestId, ok: true };
        try {
            var op = operations[msg.op];
            if (!op) throw new Error('Unknown plugin operation: ' + msg.op);
            if (!state.ui && msg.op !== 'ping') throw new Error('The editor is not ready yet.');
            answer.result = op(msg);
        } catch (e) {
            answer.ok = false;
            answer.error = e && e.message ? e.message : String(e);
        }

        post('silo.result', answer);
    }

    window.SiloPlugin = {
        version: 1,
        options: options,
        receive: receive,
        operations: operations,
        /** Lets other code running in the editor (e.g. a second plugin) reach the host. */
        post: post
    };

    // ---- installation --------------------------------------------------------------------------------------------

    // ---- the person's edits of generated cells -------------------------------------------------------------------
    // Generated cells (siloGenerated="1") and the cells data-bound nodes made (silo-bound-of) are the person's to move and
    // delete. Every model change that is not Silo's own
    // (upsertCells sets state.applying; diagram loads are root changes) is checked: generated cells removed, put back (undo) or
    // moved/resized/re-routed are reported as silo.generatedEdited { removed, restored, moved }, so the host stops putting them
    // back or moving them. Folding a container (+/-) is not a move.

    function isGenerated(cell) {
        return !!(cell && cell.value && cell.value.getAttribute &&
            (cell.value.getAttribute('siloGenerated') === '1' || !!cell.value.getAttribute('silo-bound-of')));
    }

    function installGeneratedWatch(graph) {
        var model = graph.getModel();
        model.addListener(window.mxEvent.CHANGE, function (sender, evt) {
            if (state.applying) return;
            guard('generatedWatch', function () {
                var edit = evt.getProperty('edit');
                var changes = (edit && edit.changes) || evt.getProperty('changes') || [];
                var removed = {}, restored = {}, moved = {}, expanded = {};
                var folding = changes.some(function (c) { return window.mxCollapseChange && c instanceof window.mxCollapseChange; });

                // a vertex of a data-bound tree was expanded: its node reads the level it was waiting for
                changes.forEach(function (c) {
                    if (!(window.mxCollapseChange && c instanceof window.mxCollapseChange) || model.isCollapsed(c.cell)) return;
                    var owner = getAttribute(c.cell, 'silo-node') === 'tree' ? c.cell.id : getAttribute(c.cell, 'silo-bound-of');
                    if (owner) expanded[owner] = true;
                });
                Object.keys(expanded).forEach(function (owner) { post('silo.boundExpand', { owner: owner }); });
                if (changes.some(function (c) { return window.mxRootChange && c instanceof window.mxRootChange; })) return;

                function each(cell, fn) {
                    var stack = [cell];
                    while (stack.length) {
                        var c = stack.pop();
                        fn(c);
                        for (var i = 0; i < model.getChildCount(c); i++) stack.push(model.getChildAt(c, i));
                    }
                }

                changes.forEach(function (c) {
                    if (window.mxChildChange && c instanceof window.mxChildChange) {
                        if (c.parent == null && c.previous != null) {
                            each(c.child, function (x) { if (isGenerated(x)) { removed[x.id] = true; delete restored[x.id]; } });
                        } else if (c.parent != null && c.previous == null) {
                            each(c.child, function (x) { if (isGenerated(x)) { restored[x.id] = true; delete removed[x.id]; } });
                        }
                    } else if (!folding && ((window.mxGeometryChange && c instanceof window.mxGeometryChange) ||
                                            (window.mxTerminalChange && c instanceof window.mxTerminalChange))) {
                        if (isGenerated(c.cell)) moved[c.cell.id] = true;
                    }
                });

                var report = { removed: Object.keys(removed), restored: Object.keys(restored), moved: Object.keys(moved) };
                if (report.removed.length || report.restored.length || report.moved.length) post('silo.generatedEdited', report);
            });
        });
    }

    // ---- the grid container: childLayout=siloGrid -----------------------------------------------------------------------
    //
    // Lays a container's children out in equal cells, left to right, wrapping into rows, in child order. Children keep
    // their size (gridFit=1: scaled to fill the cell, aspect ratio kept) and sit centred in their cell. Style keys:
    //   gridSpacing    space between cells (10)          gridPadding    space between the cells and the container's edge (10)
    //   gridColumns    columns; 0 fits as many as the container's width takes (0)
    //   gridCellWidth / gridCellHeight   the cell size; 0 is the largest child's (0)
    //   gridFit        1 scales each child to fill its cell, keeping its aspect ratio (0)
    //   resizeParent   1 grows / shrinks the container to fit the rows (and, with gridColumns, the columns) (1)
    // A swimlane's title area is kept clear. Up/Left and Down/Right move the selected child one place earlier / later (as
    // draw.io does in a stack layout); dragging a child drops it into the cell under the pointer.
    // VERIFY on a draw.io bump: graph.layoutManager.getLayout (wrapped), mxLayoutManager.cellsMoved -> layout.moveCell.

    var GRID_LAYOUT = 'siloGrid';

    function SiloGridLayout(graph, parent) {
        window.mxGraphLayout.call(this, graph);
        this.parent = parent;
    }

    function defineGridLayout() {
        if (SiloGridLayout.prototype instanceof window.mxGraphLayout) return;
        SiloGridLayout.prototype = Object.create(window.mxGraphLayout.prototype);
        SiloGridLayout.prototype.constructor = SiloGridLayout;

        /** The children it places: visible vertices with an absolute geometry, in child order. */
        SiloGridLayout.prototype.items = function (parent) {
            var model = this.graph.getModel(), items = [];
            for (var i = 0; i < model.getChildCount(parent); i++) {
                var c = model.getChildAt(parent, i), g = model.getGeometry(c);
                if (model.isVertex(c) && g && !g.relative && model.isVisible(c)) items.push(c);
            }
            return items;
        };

        /** The settings and cell size for a container and its items: { spacing, padding, left, top, cw, ch, cols, fit }. */
        SiloGridLayout.prototype.measure = function (parent, items) {
            var graph = this.graph, model = graph.getModel(), style = graph.getCellStyle(parent);
            function n(key, def) { var v = parseFloat(style[key]); return isFinite(v) && v >= 0 ? v : def; }
            var s = {
                spacing: n('gridSpacing', 10), padding: n('gridPadding', 10), fit: style.gridFit == '1',
                resize: mxUtils.getValue(style, 'resizeParent', '1') == '1' && !(graph.isTransparentBounds && graph.isTransparentBounds(parent))
            };
            var start = graph.getStartSize(parent) || { x: 0, y: 0, width: 0, height: 0 };
            s.left = s.padding + (start.width || 0);
            s.top = s.padding + (start.height || 0);
            s.cw = n('gridCellWidth', 0);
            s.ch = n('gridCellHeight', 0);
            var autoW = !(s.cw > 0), autoH = !(s.ch > 0);
            items.forEach(function (c) {
                var g = model.getGeometry(c);
                if (autoW) s.cw = Math.max(s.cw, g.width);
                if (autoH) s.ch = Math.max(s.ch, g.height);
            });
            s.cw = Math.max(1, s.cw);
            s.ch = Math.max(1, s.ch);
            var fixed = Math.floor(n('gridColumns', 0));
            var geo = model.getGeometry(parent);
            s.fixedColumns = fixed > 0;
            s.cols = fixed > 0 ? fixed : Math.max(1, Math.floor(((geo ? geo.width : 0) - s.left - s.padding + s.spacing) / (s.cw + s.spacing)));
            return s;
        };

        SiloGridLayout.prototype.execute = function (parent) {
            parent = parent || this.parent;
            var graph = this.graph, model = graph.getModel(), pgeo = model.getGeometry(parent);
            if (!pgeo) return;
            var items = this.items(parent);
            if (!items.length) return;
            var s = this.measure(parent, items);
            var rows = Math.ceil(items.length / s.cols);
            var cols = s.fixedColumns ? s.cols : Math.min(s.cols, items.length);

            model.beginUpdate();
            try {
                items.forEach(function (c, i) {
                    var g = model.getGeometry(c), w = g.width, h = g.height;
                    if (s.fit && w > 0 && h > 0) {
                        var k = Math.min(s.cw / w, s.ch / h);
                        w *= k; h *= k;
                    }
                    var x = s.left + (i % s.cols) * (s.cw + s.spacing) + (s.cw - w) / 2;
                    var y = s.top + Math.floor(i / s.cols) * (s.ch + s.spacing) + (s.ch - h) / 2;
                    if (Math.abs(g.x - x) > 0.01 || Math.abs(g.y - y) > 0.01 || Math.abs(g.width - w) > 0.01 || Math.abs(g.height - h) > 0.01) {
                        g = g.clone();
                        g.x = x; g.y = y; g.width = w; g.height = h;
                        model.setGeometry(c, g);
                    }
                });

                if (s.resize) {
                    var height = s.top + rows * s.ch + (rows - 1) * s.spacing + s.padding;
                    var width = s.left + cols * s.cw + (cols - 1) * s.spacing + s.padding;
                    // fitting columns: the width is the person's (it decides the columns), but never narrower than one cell
                    if (!s.fixedColumns) width = Math.max(pgeo.width, s.left + s.cw + s.padding);
                    if (Math.abs(pgeo.width - width) > 0.01 || Math.abs(pgeo.height - height) > 0.01) {
                        pgeo = pgeo.clone();
                        pgeo.width = width;
                        pgeo.height = height;
                        model.setGeometry(parent, pgeo);
                    }
                }
            } finally {
                model.endUpdate();
            }
        };

        /** A child dragged inside the container: put it in the cell under the pointer (x, y in view coordinates). */
        SiloGridLayout.prototype.moveCell = function (cell, x, y) {
            var graph = this.graph, model = graph.getModel(), parent = model.getParent(cell);
            var pstate = graph.getView().getState(parent);
            if (!pstate) return;
            var items = this.items(parent), from = items.indexOf(cell);
            if (from < 0) return;
            var s = this.measure(parent, items), scale = graph.getView().scale;
            var lx = (x - pstate.x) / scale - s.left, ly = (y - pstate.y) / scale - s.top;
            var col = Math.max(0, Math.min(s.cols - 1, Math.floor((lx + s.spacing / 2) / (s.cw + s.spacing))));
            var row = Math.max(0, Math.floor((ly + s.spacing / 2) / (s.ch + s.spacing)));
            var to = Math.max(0, Math.min(items.length - 1, row * s.cols + col));
            if (to !== from) model.add(parent, cell, parent.getIndex(items[to]));
        };
    }

    /** Teaches a graph's layout manager childLayout=siloGrid (the editor's graph, and the scratch graphs of the previews). */
    function installGridLayout(graph) {
        var manager = graph && graph.layoutManager;
        if (!manager || manager.siloGrid) return;
        defineGridLayout();
        var getLayout = manager.getLayout;
        manager.getLayout = function (cell, eventName) {
            var style = cell && this.graph.getCellStyle(cell);
            if (style && style.childLayout === GRID_LAYOUT) {
                // the same gate draw.io's own layouts use: not collapsed, and on BEGIN_UPDATE only when the parent has a layout too
                var parent = this.graph.model.getParent(cell);
                if (this.graph.isCellCollapsed(cell) || (eventName == mxEvent.BEGIN_UPDATE && !this.hasLayout(parent, eventName))) return null;
                return new SiloGridLayout(this.graph, cell);
            }
            return getLayout.apply(this, arguments);
        };
        manager.siloGrid = true;
    }

    /** Up/Left and Down/Right on a single selected child of a grid container move it one place earlier / later. */
    function installGridKeys(ui) {
        var graph = ui.editor.graph;
        document.addEventListener('keydown', function (e) {
            var back = e.key === 'ArrowUp' || e.key === 'ArrowLeft', ahead = e.key === 'ArrowDown' || e.key === 'ArrowRight';
            if ((!back && !ahead) || e.ctrlKey || e.metaKey || e.altKey) return;
            guard('gridKeys', function () {
                if (graph.isEditing() || (ui.dialogs && ui.dialogs.length) || !graph.isEnabled() || graph.getSelectionCount() !== 1) return;
                var t = e.target;
                if (t && t !== ui.clipboardElt && t !== ui.typingShim &&
                    (t.isContentEditable || /^(TEXTAREA|SELECT|INPUT)$/.test(t.tagName))) return;
                var model = graph.getModel(), cell = graph.getSelectionCell(), parent = model.getParent(cell);
                if (!model.isVertex(cell) || graph.isCellLocked(cell) || !parent) return;
                var layout = graph.layoutManager && graph.layoutManager.getLayout(parent);
                if (!(layout instanceof SiloGridLayout)) return;
                e.preventDefault();
                e.stopImmediatePropagation();
                var items = layout.items(parent), i = items.indexOf(cell), to = i + (back ? -1 : 1);
                if (i < 0 || to < 0 || to >= items.length) return;
                model.add(parent, cell, parent.getIndex(items[to]));
            });
        }, true);
    }

    // ---- color nudge keys: step the fill / line color's R, G, B or A by a fixed amount --------------------------------

    /**
     * Keys that step the selection's fill and/or line color along one channel. Bindings come from the host
     * (DrawioOptions.ColorNudgeKeys) as "target.channel+=Keys" or "target.channel-=Keys", e.g. "fill.r+=Ctrl+Alt+R",
     * where target is fill, line or both, channel is r, g, b or a, and Keys is modifiers (Ctrl, Alt, Shift, Meta) plus a
     * key (a letter, a digit, or a KeyboardEvent.key / .code name such as ArrowUp or BracketLeft). R, G and B change the
     * hex color (fillColor / strokeColor); A changes fillOpacity / strokeOpacity, read as 0..255. Values clamp at 0 and
     * 255. A cell without a color starts from draw.io's defaults (white fill, black line).
     * VERIFY on a version change: graph.getEditableCells, graph.getCellStyle, graph.setCellStyles.
     */
    function parseNudgeBinding(text) {
        var m = /^\s*(fill|line|stroke|both)\s*\.\s*([rgba])\s*([+-])\s*=\s*(.+?)\s*$/i.exec(text || '');
        if (!m) return null;
        var parts = m[4].split('+').map(function (p) { return p.trim(); }).filter(function (p) { return p.length; });
        // "Ctrl+Alt++" style bindings: a trailing empty part means the key is "+"
        if (/\+\s*\+\s*$/.test(m[4])) parts.push('+');
        if (!parts.length) return null;
        var key = parts.pop(), mods = { ctrl: false, alt: false, shift: false, meta: false };
        for (var i = 0; i < parts.length; i++) {
            var p = parts[i].toLowerCase();
            if (p === 'ctrl' || p === 'control') mods.ctrl = true;
            else if (p === 'alt' || p === 'option') mods.alt = true;
            else if (p === 'shift') mods.shift = true;
            else if (p === 'meta' || p === 'win' || p === 'cmd') mods.meta = true;
            else return null;
        }
        var target = m[1].toLowerCase();
        return {
            text: text.trim(),
            targets: target === 'both' ? ['fill', 'line'] : [target === 'stroke' ? 'line' : target],
            channel: m[2].toLowerCase(),
            sign: m[3] === '+' ? 1 : -1,
            mods: mods,
            key: key
        };
    }

    function nudgeKeyMatches(b, e) {
        if (!!e.ctrlKey !== b.mods.ctrl || !!e.altKey !== b.mods.alt || !!e.shiftKey !== b.mods.shift || !!e.metaKey !== b.mods.meta) return false;
        var k = b.key, code = e.code || '';
        // e.code first (layout-independent); keyCode when there is no code (synthesized input, some remote-desktop setups)
        if (/^[a-z]$/i.test(k)) return code ? code === 'Key' + k.toUpperCase() : e.keyCode === k.toUpperCase().charCodeAt(0);
        if (/^[0-9]$/.test(k)) return code ? code === 'Digit' + k || code === 'Numpad' + k : e.keyCode === 48 + +k || e.keyCode === 96 + +k;
        return code.toLowerCase() === k.toLowerCase() || (e.key || '').toLowerCase() === k.toLowerCase();
    }

    function nudgeHex(value, fallback) {
        var m = /#([0-9a-f]{6}|[0-9a-f]{3})\b/i.exec(value || '');
        var hex = m ? m[1] : fallback;
        if (hex.length === 3) hex = hex.replace(/./g, '$&$&');
        return [parseInt(hex.substr(0, 2), 16), parseInt(hex.substr(2, 2), 16), parseInt(hex.substr(4, 2), 16)];
    }

    function nudgeToHex(rgb) {
        return '#' + rgb.map(function (v) { return ('0' + v.toString(16)).slice(-2); }).join('').toUpperCase();
    }

    function nudgeColors(ui, binding, step) {
        var graph = ui.editor.graph;
        var cells = graph.getSelectionCells();
        if (typeof graph.getEditableCells === 'function') cells = graph.getEditableCells(cells);
        if (!cells || !cells.length) return null;

        var delta = binding.sign * step, report = [];
        graph.getModel().beginUpdate();
        try {
            cells.forEach(function (cell) {
                var style = graph.getCellStyle(cell) || {};
                binding.targets.forEach(function (target) {
                    var colorKey = target === 'fill' ? 'fillColor' : 'strokeColor';
                    var opacityKey = target === 'fill' ? 'fillOpacity' : 'strokeOpacity';
                    if (binding.channel === 'a') {
                        var pct = style[opacityKey] != null && style[opacityKey] !== '' ? parseFloat(style[opacityKey]) : 100;
                        if (isNaN(pct)) pct = 100;
                        var a = Math.max(0, Math.min(255, Math.round(pct * 2.55) + delta));
                        var next = Math.round(a / 2.55);
                        graph.setCellStyles(opacityKey, next === 100 ? null : String(next), [cell]);
                        report.push(target + ' A ' + ('0' + a.toString(16)).slice(-2).toUpperCase());
                    } else {
                        var rgb = nudgeHex(style[colorKey], target === 'fill' ? 'FFFFFF' : '000000');
                        var i = 'rgb'.indexOf(binding.channel);
                        rgb[i] = Math.max(0, Math.min(255, rgb[i] + delta));
                        var hex = nudgeToHex(rgb);
                        graph.setCellStyles(colorKey, hex, [cell]);
                        report.push(target + ' ' + hex);
                    }
                });
            });
        } finally {
            graph.getModel().endUpdate();
        }
        return report;
    }

    function installColorNudgeKeys(ui) {
        var graph = ui.editor.graph;
        var step = Math.max(1, Math.min(255, parseInt(options.colorNudgeStep, 10) || 16));
        var bindings = (options.colorNudgeKeys || []).map(function (t) {
            var b = parseNudgeBinding(t);
            if (!b) log('ignored color nudge binding: ' + t);
            return b;
        }).filter(Boolean);
        if (!bindings.length) return;

        document.addEventListener('keydown', function (e) {
            if (e.key === 'Control' || e.key === 'Alt' || e.key === 'Shift' || e.key === 'Meta') return;
            var binding = bindings.filter(function (b) { return nudgeKeyMatches(b, e); })[0];
            if (!binding) return;
            guard('colorNudgeKeys', function () {
                if (graph.isEditing() || (ui.dialogs && ui.dialogs.length) || !graph.isEnabled()) return;
                var t = e.target;
                if (t && t !== ui.clipboardElt && t !== ui.typingShim &&
                    (t.isContentEditable || /^(TEXTAREA|SELECT)$/.test(t.tagName) ||
                     (t.tagName === 'INPUT' && !/^(checkbox|radio|button|range|color)$/i.test(t.type)))) return;
                e.preventDefault();
                e.stopImmediatePropagation();
                var report = nudgeColors(ui, binding, step);
                if (report && report.length && ui.editor && typeof ui.editor.setStatus === 'function')
                    ui.editor.setStatus(mxUtils.htmlEntities(report.slice(0, 2).join(', ') + (report.length > 2 ? ', ...' : '')));
            });
        }, true);
        log('color nudge keys: ' + bindings.map(function (b) { return b.text; }).join('; '));
    }

    function install(ui) {
        state.ui = ui;
        state.graph = ui.editor.graph;
        var features = {};

        features.menu = guard('menu', function () { installMenu(ui); return true; }) === true;
        features.contextMenu = guard('contextMenu', function () { installContextMenu(ui); return true; }) === true;
        features.selection = guard('selection', function () { installSelectionEvents(state.graph); return true; }) === true;
        features.clicks = guard('clicks', function () { installClickEvents(state.graph); return true; }) === true;
        features.generatedWatch = guard('generatedWatch', function () { installGeneratedWatch(state.graph); return true; }) === true;
        features.propertiesPanel = guard('propertiesPanel', function () { installPropertiesPanel(ui); return true; }) === true;
        features.styleEditor = guard('styleEditor', function () { installStyleEditor(ui); return true; }) === true;
        // after propertiesPanel: its init wrappers go around the Properties section's
        features.stylePanels = guard('stylePanels', function () { installStylePanels(ui); return true; }) === true;
        features.clipboardKeys = guard('clipboardKeys', function () { installClipboardKeys(ui); return true; }) === true;
        features.gridLayout = guard('gridLayout', function () { installGridLayout(state.graph); installGridKeys(ui); return true; }) === true;
        features.colorNudgeKeys = guard('colorNudgeKeys', function () { installColorNudgeKeys(ui); return true; }) === true;
        features.formatResizer = options.resizableFormat === false ? false : guard('formatResizer', function () { installFormatResizer(ui); return true; }) === true;

        post('silo.ready', {
            version: window.EditorUi && window.EditorUi.VERSION ? window.EditorUi.VERSION : null,
            features: features
        });
        log('installed');
    }

    // Wait for draw.io to define Draw.loadPlugin (it does so while the App starts; it is only defined when plugins are
    // not disabled with plugins=0), then register. Give up after a minute and report it.
    var started = Date.now();
    var timer = setInterval(function () {
        if (window.Draw && typeof window.Draw.loadPlugin === 'function') {
            clearInterval(timer);
            window.Draw.loadPlugin(function (ui) {
                guard('install', function () { install(ui); });
            });
        } else if (Date.now() - started > 60000) {
            clearInterval(timer);
            post('silo.error', { section: 'install', message: 'Draw.loadPlugin never appeared (plugins disabled, or a different draw.io version).' });
        }
    }, 25);
})();
