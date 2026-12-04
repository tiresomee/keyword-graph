// Допоміжні функції для Blazor (JS interop): стовпчикові діаграми (Chart.js) та інтерактивний граф (vis-network)
window.kw = {
    _charts: {},
    _net: null,
    _nodes: null,

    bar: function (id, labelsJson, datasetsJson, title) {
        var el = document.getElementById(id);
        if (!el || typeof Chart === 'undefined') return;
        if (this._charts[id]) { this._charts[id].destroy(); }
        var colors = ['#4C78A8', '#F58518', '#54A24B', '#E45756'];
        var ds = JSON.parse(datasetsJson).map(function (d, i) {
            return { label: d.label, data: d.data, backgroundColor: colors[i % colors.length], borderRadius: 4 };
        });
        this._charts[id] = new Chart(el, {
            type: 'bar',
            data: { labels: JSON.parse(labelsJson), datasets: ds },
            options: {
                responsive: true, maintainAspectRatio: false,
                scales: { y: { min: 0, max: 1 } },
                plugins: { title: { display: true, text: title } }
            }
        });
    },

    // стовпчикова діаграма з автоматичною шкалою (кількості)
    barAuto: function (id, labelsJson, valuesJson, title) {
        var el = document.getElementById(id);
        if (!el || typeof Chart === 'undefined') return;
        if (this._charts[id]) { this._charts[id].destroy(); }
        this._charts[id] = new Chart(el, {
            type: 'bar',
            data: { labels: JSON.parse(labelsJson), datasets: [{ label: title, data: JSON.parse(valuesJson), backgroundColor: '#4C78A8', borderRadius: 4 }] },
            options: { responsive: true, maintainAspectRatio: false, plugins: { legend: { display: false }, title: { display: true, text: title } },
                       scales: { y: { beginAtZero: true, ticks: { precision: 0 } } } }
        });
    },

    // горизонтальна стовпчикова діаграма, укр. + англ. стеком
    barStack: function (id, labelsJson, ukJson, enJson) {
        var el = document.getElementById(id);
        if (!el || typeof Chart === 'undefined') return;
        if (this._charts[id]) { this._charts[id].destroy(); }
        this._charts[id] = new Chart(el, {
            type: 'bar',
            data: { labels: JSON.parse(labelsJson), datasets: [
                { label: 'статті uk', data: JSON.parse(ukJson), backgroundColor: '#2f6fdb' },
                { label: 'статті en', data: JSON.parse(enJson), backgroundColor: '#e8a317' } ] },
            options: { indexAxis: 'y', responsive: true, maintainAspectRatio: false,
                       scales: { x: { stacked: true, beginAtZero: true, ticks: { precision: 0 }, title: { display: true, text: 'у скількох статтях поняття є ключовим' } }, y: { stacked: true } } }
        });
    },

    // відображення формул KaTeX: <span class="tex" data-tex="..." data-display="1">
    math: function () {
        if (typeof katex === 'undefined') return;
        document.querySelectorAll('.tex').forEach(function (el) {
            if (el.dataset.done === el.dataset.tex) return;
            try { katex.render(el.dataset.tex, el, { displayMode: el.dataset.display === '1', throwOnError: false }); el.dataset.done = el.dataset.tex; }
            catch (e) { el.textContent = el.dataset.tex; }
        });
    },

    graph: function (id, nodesJson, edgesJson, colorMode, showLabels) {
        var el = document.getElementById(id);
        if (!el || typeof vis === 'undefined') return;
        var P = ['#4C78A8', '#F58518', '#54A24B', '#E45756', '#72B7B2', '#B279A2', '#FF9DA6', '#9D755D', '#BAB0AC', '#EECA3B', '#1F77B4', '#8C564B'];
        var L = { 'uk': '#2f6fdb', 'en': '#e8a317', 'en+uk': '#2aa56b' };
        var nodes = JSON.parse(nodesJson).map(function (n) {
            var c = colorMode === 'lang' ? (L[n.lang] || '#888888') : P[(n.community < 0 ? 0 : n.community) % P.length];
            return {
                id: n.id, label: showLabels ? n.label : '', title: n.title, value: n.value,
                color: { background: c, border: c, highlight: { background: c, border: '#000000' }, hover: { background: c, border: '#000000' } },
                font: { size: 13, color: '#1b2733', strokeWidth: 3, strokeColor: '#ffffff' }
            };
        });
        var edges = JSON.parse(edgesJson).map(function (e) {
            return { from: e.s, to: e.t, value: e.w, title: 'вага ' + e.w.toFixed(3) };
        });
        this._nodes = new vis.DataSet(nodes);
        this._edgeSet = new vis.DataSet(edges);
        var data = { nodes: this._nodes, edges: this._edgeSet };
        var options = {
            nodes: { shape: 'dot', scaling: { min: 7, max: 34 } },
            edges: { color: { color: '#9aa5b1', opacity: 0.55 }, smooth: false, scaling: { min: 0.5, max: 5 } },
            physics: {
                solver: 'forceAtlas2Based',
                forceAtlas2Based: { gravitationalConstant: -70, springLength: 95, springConstant: 0.06 },
                stabilization: { iterations: 250 }
            },
            interaction: { hover: true, tooltipDelay: 80 }
        };
        if (this._net) { this._net.destroy(); }
        var net = new vis.Network(el, data, options);
        net.once('stabilizationIterationsDone', function () { net.setOptions({ physics: false }); });
        this._net = net;
    },


    // граф співавторства: колір — компонента зв'язності, розмір — кількість статей, підпис і товщина ребра — спільні статті
    authorGraph: function (id, nodesJson, edgesJson) {
        var el = document.getElementById(id);
        if (!el || typeof vis === 'undefined') return;
        var P = ['#4C78A8', '#F58518', '#54A24B', '#E45756', '#72B7B2', '#B279A2', '#FF9DA6', '#9D755D', '#BAB0AC', '#EECA3B', '#1F77B4', '#8C564B'];
        var nodes = JSON.parse(nodesJson).map(function (n) {
            var c = P[n.component % P.length];
            return {
                id: n.id, label: n.label, title: n.title, value: n.value,
                color: { background: c, border: c, highlight: { background: c, border: '#000000' }, hover: { background: c, border: '#000000' } },
                font: { size: 13, color: '#1b2733', strokeWidth: 3, strokeColor: '#ffffff' }
            };
        });
        var edges = JSON.parse(edgesJson).map(function (e) {
            return { from: e.s, to: e.t, value: e.w, label: e.w > 1 ? String(e.w) : undefined, title: e.title };
        });
        this._nodes = new vis.DataSet(nodes);
        this._edgeSet = new vis.DataSet(edges);
        var options = {
            nodes: { shape: 'dot', scaling: { min: 8, max: 30 } },
            edges: { color: { color: '#7d8a99', opacity: 0.7 }, smooth: false, scaling: { min: 1, max: 7 }, font: { size: 12, align: 'middle', strokeWidth: 3, strokeColor: '#ffffff' } },
            physics: { solver: 'forceAtlas2Based', forceAtlas2Based: { gravitationalConstant: -60, springLength: 110, springConstant: 0.07 }, stabilization: { iterations: 250 } },
            interaction: { hover: true, tooltipDelay: 80 }
        };
        if (this._net) { this._net.destroy(); }
        var net = new vis.Network(el, { nodes: this._nodes, edges: this._edgeSet }, options);
        net.once('stabilizationIterationsDone', function () { net.setOptions({ physics: false }); });
        this._net = net;
    },

    // пошук вершини за фрагментом підпису; повертає кількість знайдених
    focusNode: function (text) {
        if (!this._net || !this._nodes || !text) return 0;
        var t = text.toLowerCase();
        var hits = this._nodes.get().filter(function (n) { return (n.title || '').toLowerCase().indexOf(t) >= 0; });
        if (hits.length === 0) return 0;
        this._net.selectNodes(hits.map(function (n) { return n.id; }));
        this._net.focus(hits[0].id, { scale: 1.3, animation: { duration: 500 } });
        return hits.length;
    },

    // виділити найкоротший шлях: вершини та ребра вздовж нього
    highlightPath: function (idsJson) {
        if (!this._net || !this._edgeSet) return;
        var ids = JSON.parse(idsJson), eids = [], es = this._edgeSet;
        for (var i = 0; i + 1 < ids.length; i++) {
            var a = ids[i], b = ids[i + 1];
            es.get({ filter: function (e) { return (e.from === a && e.to === b) || (e.from === b && e.to === a); } })
                .forEach(function (e) { eids.push(e.id); });
        }
        this._net.setSelection({ nodes: ids, edges: eids }, { highlightEdges: false });
        this._net.fit({ nodes: ids, animation: true });
    },

    fit: function () { if (this._net) this._net.fit({ animation: true }); }
};
