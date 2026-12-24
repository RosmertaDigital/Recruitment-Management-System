// Draws <div data-chart="json"> with ECharts. The table on the page holds the same figures, so a chart adds no
// information that somebody who cannot see it would miss. Tooltips are drawn in the canvas: HTML ones need inline styles.
(() => {
    'use strict';
    const token = name => getComputedStyle(document.documentElement).getPropertyValue(name).trim();
    const [ink, muted, line, surface] = ['--ink', '--muted', '--line', '--surface'].map(token);
    // One series carries no identity and has the brand colour. Several take these in fixed order; neighbours are told apart by colour-blind readers too.
    const many = ['--series-1', '--series-2', '--series-3', '--series-4'].map(token);
    const font = getComputedStyle(document.body).fontFamily;
    const compact = new Intl.NumberFormat('en-IN', { notation: 'compact', maximumFractionDigits: 1 });
    const full = new Intl.NumberFormat('en-IN', { maximumFractionDigits: 1 });

    document.querySelectorAll('[data-chart]').forEach(box => {
        const { labels, series, stacked, upright, unit } = JSON.parse(box.dataset.chart);
        const show = (value, format) => unit === '₹' ? `₹${format.format(value)}` : unit ? `${format.format(value)} ${unit}` : format.format(value);
        // Less than a tenth of a day is not nothing, and must not look like many days either.
        const label = value => !value ? '' : unit === 'days' && value < .05 ? '<0.1' : unit === '₹' ? show(value, compact) : compact.format(value);
        const shown = stacked ? series.filter(s => s.values.some(v => v > 0)) : series;
        const category = { type: 'category', data: labels, inverse: !upright, axisTick: { show: false }, axisLine: { lineStyle: { color: line } }, axisLabel: { color: ink, fontSize: 12, ...(upright ? {} : { width: Math.min(230, box.clientWidth * .42), overflow: 'truncate' }) } };
        const value = { type: 'value', minInterval: unit ? 0 : 1, max: unit === 'days' && series.every(s => s.values.every(v => v < 1)) ? 1 : undefined, splitLine: { lineStyle: { color: line } }, axisLabel: { color: muted, fontSize: 11, hideOverlap: true, formatter: v => unit === '₹' ? show(v, compact) : compact.format(v) } };
        const chart = echarts.init(box, null, { renderer: 'canvas' });
        chart.setOption({
            animation: !matchMedia('(prefers-reduced-motion: reduce)').matches, animationDuration: 300,
            textStyle: { fontFamily: font },
            color: series.length === 1 ? [token('--brand')] : many,
            grid: { left: 4, right: 52, top: shown.length > 1 ? 40 : 10, bottom: 4, containLabel: true },
            legend: shown.length > 1 ? { top: 0, left: 0, itemWidth: 12, itemHeight: 12, itemGap: 18, textStyle: { color: ink }, data: shown.map(s => s.name) } : undefined,
            tooltip: { trigger: 'axis', renderMode: 'richText', confine: true, axisPointer: { type: 'shadow', shadowStyle: { color: 'rgba(32, 65, 145, .06)' } }, backgroundColor: surface, borderColor: line, textStyle: { color: ink, fontSize: 12 }, valueFormatter: v => show(v, full) },
            xAxis: upright ? category : value, yAxis: upright ? value : category,
            series: shown.map(s => ({
                name: s.name, type: 'bar', data: s.values, barMaxWidth: 20, barGap: '12%', stack: stacked ? 'all' : undefined,
                itemStyle: { color: series.length === 1 ? undefined : many[series.indexOf(s)], borderRadius: stacked ? 0 : upright ? [4, 4, 0, 0] : [0, 4, 4, 0], ...(stacked ? { borderColor: surface, borderWidth: 1 } : {}) },
                // A figure at the end of each bar, unless parts are stacked: there the tooltip and the table say it.
                label: stacked ? undefined : { show: labels.length <= 24, position: upright ? 'top' : 'right', color: ink, fontSize: 11, formatter: p => label(p.value) }
            }))
        });
        new ResizeObserver(() => chart.resize()).observe(box);
    });
})();
