(function () {
    const MAP_EVENT_PREFIX = 'COASTAL_MAP_EVENT:';

    const state = {
        trafficCameras: [],
        hlsCameras: [],
        liveFeeds: [],
        selectedLiveFeedIds: new Set(),
        selectedCameraId: null,
        isLiveFeedMode: false,
        isAlprEnabled: false,
        isRadioEnabled: false,
        isNordTheme: false
    };

    let map;
    let markerLayer;
    let alprLayer;
    let alprReaders = [];
    let markerRegistry = [];
    let activeBaseLayer;
    let layerControl;

    function escapeHtml(str) {
        if (typeof str !== 'string') return '';
        return str
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;')
            .replace(/'/g, '&#39;');
    }

    function emitMapEvent(payload) {
        try {
            console.log(MAP_EVENT_PREFIX + JSON.stringify(payload));
        } catch (error) {
            console.error('Failed to emit map event', error);
        }
    }

    function onCameraMarkerSelected(cameraId, sourceKind) {
        emitMapEvent({
            type: 'camera',
            cameraId,
            sourceKind
        });
    }

    function onFeedMarkerSelected(feedId) {
        emitMapEvent({
            type: 'feed',
            feedId
        });
    }

    function ensureMapCreated() {
        if (map) {
            return;
        }

        const bounds = L.latLngBounds(L.latLng(25.8, -106.6), L.latLng(36.5, -93.5));

        const darkBase = L.tileLayer('https://server.arcgisonline.com/ArcGIS/rest/services/Canvas/World_Dark_Gray_Base/MapServer/tile/{z}/{y}/{x}', {
            attribution: 'Esri',
            maxZoom: 18
        });
        const darkRef = L.tileLayer('https://server.arcgisonline.com/ArcGIS/rest/services/Canvas/World_Dark_Gray_Reference/MapServer/tile/{z}/{y}/{x}', {
            attribution: '',
            maxZoom: 18
        });
        const darkMode = L.layerGroup([darkBase, darkRef]);

        const satBase = L.tileLayer('https://server.arcgisonline.com/ArcGIS/rest/services/World_Imagery/MapServer/tile/{z}/{y}/{x}', {
            attribution: 'Esri, Maxar',
            maxZoom: 19
        });
        const satLabels = L.tileLayer('https://services.arcgisonline.com/ArcGIS/rest/services/Reference/World_Boundaries_and_Places/MapServer/tile/{z}/{y}/{x}', {
            attribution: '',
            maxZoom: 19
        });
        const satellite = L.layerGroup([satBase, satLabels]);

        map = L.map('map', {
            center: [31.0, -97.5],
            zoom: 6,
            minZoom: 4,
            maxZoom: 18,
            zoomSnap: 0,
            zoomDelta: 0.5,
            zoomControl: true,
            touchZoom: true,
            scrollWheelZoom: true,
            bounceAtZoomLimits: false,
            maxBounds: bounds,
            maxBoundsViscosity: 1.0
        });

        map.scrollWheelZoom.enable();
        map.touchZoom.enable();

        activeBaseLayer = darkMode;
        darkMode.addTo(map);
        layerControl = L.control.layers({ 'Dark Mode': darkMode, Satellite: satellite });
        layerControl.addTo(map);

        markerLayer = L.layerGroup().addTo(map);
        setupPinchZoom(map);
    }

    function setupPinchZoom(leafletMap) {
        const container = leafletMap.getContainer();
        container.addEventListener(
            'wheel',
            event => {
                if (!event.ctrlKey) {
                    return;
                }
                event.preventDefault();
                event.stopPropagation();
                const currentZoom = leafletMap.getZoom();
                const direction = event.deltaY < 0 ? 1 : -1;
                const zoomStep = Math.max(0.1, Math.min(0.8, Math.abs(event.deltaY) / 300));
                leafletMap.setZoom(currentZoom + direction * zoomStep, { animate: false });
            },
            { passive: false }
        );
    }

    // Nord palette blues: Nord 9 = #81A1C1, Nord 10 = #5E81AC, Nord 8 = #88C0D0
    const NORD_BLUE = '#81A1C1';
    const LIVE_RED   = '#c0392b';

    function getMarkerStyle(kind, camera) {
        if (kind === 'traffic') {
            // Live traffic cameras (have both a snapshot and HLS stream) use a red accent.
            if (camera && camera.type === 'hls') {
                return { radius: 7, fillColor: LIVE_RED, color: '#000', weight: 2, opacity: 1, fillOpacity: 0.9 };
            }
            return { radius: 6, fillColor: NORD_BLUE, color: '#000', weight: 2, opacity: 1, fillOpacity: 0.9 };
        }
        if (kind === 'hls-camera') {
            return { radius: 6, fillColor: LIVE_RED, color: '#000', weight: 1, opacity: 1, fillOpacity: 0.9 };
        }
        if (kind === 'feed') {
            return { radius: 7, fillColor: NORD_BLUE, color: '#000', weight: 2, opacity: 1, fillOpacity: 0.9 };
        }
        return { radius: 6, fillColor: NORD_BLUE, color: '#000', weight: 2, opacity: 1, fillOpacity: 0.9 };
    }

    // --- Marker creation ---

    function addCameraMarker(camera, kind) {
        const style = getMarkerStyle(kind, camera);

        const marker = L.circleMarker([camera.lat, camera.lng], style)
            .addTo(markerLayer);

        markerRegistry.push({ id: camera.id, marker, kind, baseStyle: style });

        marker.on('click', () => {
            onCameraMarkerSelected(camera.id, kind);
        });
    }

    function addFeedMarker(feed) {
        if (typeof feed.lat !== 'number' || typeof feed.lng !== 'number') {
            return;
        }

        const style = getMarkerStyle('feed');
        const marker = L.circleMarker([feed.lat, feed.lng], style).addTo(markerLayer);

        markerRegistry.push({ id: feed.id, marker, kind: 'feed', baseStyle: style });

        marker.on('click', () => { onFeedMarkerSelected(feed.id); });
    }

    function applySelectionStyles() {
        markerRegistry.forEach(item => {
            const isSelected = item.id === state.selectedCameraId;
            const liveFeedSelected = item.kind === 'feed' && state.selectedLiveFeedIds.has(item.id);

            item.marker.setStyle({
                radius:      isSelected || liveFeedSelected ? item.baseStyle.radius + 2      : item.baseStyle.radius,
                weight:      isSelected || liveFeedSelected ? item.baseStyle.weight + 1      : item.baseStyle.weight,
                fillOpacity: isSelected || liveFeedSelected ? 1                              : item.baseStyle.fillOpacity
            });
        });
    }

    function renderMarkers() {
        ensureMapCreated();

        markerLayer.clearLayers();
        markerRegistry = [];

        state.trafficCameras.forEach(camera => addCameraMarker(camera, 'traffic'));
        state.hlsCameras.forEach(camera => addCameraMarker(camera, 'hls-camera'));
        state.liveFeeds.forEach(feed => addFeedMarker(feed));

        applySelectionStyles();

        console.log(
            `[CoastalMap] Loaded ${state.trafficCameras.length} traffic cams, ` +
            `${state.hlsCameras.length} HLS cams, ${state.liveFeeds.length} live feeds.`
        );

        const camCount = document.getElementById('cam-count');
        const hlsCount = document.getElementById('hls-count');
        if (camCount) camCount.textContent = String(state.trafficCameras.length);
        if (hlsCount) hlsCount.textContent = String(state.hlsCameras.length);
    }

    async function fetchALPRReaders() {
        if (!map) return;
        try {
            const bounds = map.getBounds();
            const bbox = `${bounds.getSouth()},${bounds.getWest()},${bounds.getNorth()},${bounds.getEast()}`;
            const query = `[out:json][timeout:25];(node["surveillance:type"="ALPR"](${bbox}););out body;`;
            const response = await fetch('https://overpass-api.de/api/interpreter', {
                method: 'POST',
                body: query
            });
            const data = await response.json();
            alprReaders = Array.isArray(data.elements) ? data.elements : [];
        } catch (error) {
            console.error('ALPR fetch failed:', error);
            alprReaders = [];
        }
    }

    async function showALPRReaders() {
        if (!map) return;
        if (!alprReaders.length) await fetchALPRReaders();
        if (alprLayer) map.removeLayer(alprLayer);

        alprLayer = L.layerGroup();
        alprReaders.forEach(reader => {
            const marker = L.circleMarker([reader.lat, reader.lon], {
                radius: 4, fillColor: '#ff0a54', color: '#000',
                weight: 2, opacity: 1, fillOpacity: 0.9
            }).addTo(alprLayer);

            const tags = reader.tags || {};
            marker.bindPopup(
                `<div style="min-width:180px;"><div style="font-weight:700;color:#ff0a54;">ALPR READER</div>` +
                `<div style="font-size:9px;color:#2a5298;"><strong>Direction:</strong> ${escapeHtml(tags.direction || '?')}°<br>` +
                `<strong>Mfg:</strong> ${escapeHtml(tags.manufacturer || '?')}</div></div>`
            );
        });

        alprLayer.addTo(map);
    }

    function hideALPRReaders() {
        if (map && alprLayer) map.removeLayer(alprLayer);
    }

    // ── Nord theme map tiles ────────────────────────────────────────────────
    // CartoDB Positron (dark variant) complements the Nord palette well.
    let nordBaseLayer;

    function buildNordLayer() {
        if (nordBaseLayer) return nordBaseLayer;
        const base = L.tileLayer('https://{s}.basemaps.cartocdn.com/dark_all/{z}/{x}/{y}{r}.png', {
            attribution: '&copy; OpenStreetMap &copy; CARTO',
            subdomains: 'abcd',
            maxZoom: 20
        });
        nordBaseLayer = L.layerGroup([base]);
        return nordBaseLayer;
    }

    function applyMapTheme(useNord) {
        if (!map) return;
        state.isNordTheme = useNord;

        // Swap the background color of the map container.
        map.getContainer().style.background = useNord ? '#2E3440' : '#1a1a2e';

        if (useNord) {
            const nord = buildNordLayer();
            if (activeBaseLayer) map.removeLayer(activeBaseLayer);
            nord.addTo(map);
            activeBaseLayer = nord;
        } else {
            // Restore the default dark mode tiles.
            if (activeBaseLayer) map.removeLayer(activeBaseLayer);
            const darkBase = L.tileLayer('https://server.arcgisonline.com/ArcGIS/rest/services/Canvas/World_Dark_Gray_Base/MapServer/tile/{z}/{y}/{x}', {
                attribution: 'Esri', maxZoom: 18
            });
            const darkRef = L.tileLayer('https://server.arcgisonline.com/ArcGIS/rest/services/Canvas/World_Dark_Gray_Reference/MapServer/tile/{z}/{y}/{x}', {
                attribution: '', maxZoom: 18
            });
            const darkMode = L.layerGroup([darkBase, darkRef]);
            darkMode.addTo(map);
            activeBaseLayer = darkMode;
        }
    }

    window.CoastalMap = {
        initialize(payload) {
            ensureMapCreated();

            const data = payload || {};
            state.trafficCameras = Array.isArray(data.trafficCameras) ? data.trafficCameras : [];
            state.hlsCameras     = Array.isArray(data.hlsCameras)     ? data.hlsCameras     : [];
            state.liveFeeds      = Array.isArray(data.liveFeeds)      ? data.liveFeeds      : [];
            state.selectedLiveFeedIds = new Set(Array.isArray(data.selectedLiveFeedIds) ? data.selectedLiveFeedIds : []);
            state.selectedCameraId    = data.selectedCameraId || null;
            state.isLiveFeedMode      = !!data.isLiveFeedMode;

            renderMarkers();
        },

        setSelection(cameraId) {
            state.selectedCameraId = cameraId || null;
            applySelectionStyles();
        },

        flyTo(lat, lng, zoom) {
            if (!map || typeof lat !== 'number' || typeof lng !== 'number') return;
            map.flyTo([lat, lng], typeof zoom === 'number' ? zoom : 14, { duration: 0.8 });
        },

        setLiveMode(isLiveMode) {
            state.isLiveFeedMode = !!isLiveMode;
        },

        setTheme(useNord) {
            applyMapTheme(!!useNord);
        },

        toggleLayer(name, enabled) {
            if (name === 'alpr') {
                if (enabled) { showALPRReaders(); } else { hideALPRReaders(); }
                return;
            }
            if (name === 'radio') {
                state.isRadioEnabled = !!enabled;
            }
        }
    };

    window.onCameraMarkerSelected = onCameraMarkerSelected;
    window.onFeedMarkerSelected   = onFeedMarkerSelected;
})();
