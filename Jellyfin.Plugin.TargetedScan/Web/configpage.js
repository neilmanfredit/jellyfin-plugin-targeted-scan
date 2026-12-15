/* eslint-env browser */
/* global ApiClient, Dashboard */
'use strict';

export default function (view) {
    function apiGet(path) {
        return ApiClient.ajax({ type: 'GET', url: ApiClient.getUrl(path), dataType: 'json' });
    }

    function apiPost(path, body) {
        return ApiClient.ajax({
            type: 'POST',
            url: ApiClient.getUrl(path),
            data: JSON.stringify(body),
            contentType: 'application/json',
        });
    }

    function esc(s) {
        return String(s == null ? '' : s)
            .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
    }

    const $ = (id) => view.querySelector('#' + id);
    let timer = null;

    function loadConfig() {
        Dashboard.showLoadingMsg();
        apiGet('TargetedScan/Configuration').then((c) => {
            $('tsDelay').value = c.delaySeconds;
            $('tsMappings').value = c.pathMappings || '';
            $('tsFallback').checked = !!c.fallbackToLibraryMonitor;
            $('tsRemove').checked = c.removeMissingItems !== false;
        }).catch(() => Dashboard.alert('Could not load Targeted Scan settings.'))
            .finally(() => Dashboard.hideLoadingMsg());
    }

    function renderRecent(s) {
        $('tsPending').textContent = s.pending ? `(${s.pending} waiting)` : '';
        const rows = (s.recent || []).map((r) => {
            const cls = r.action === 'Added' ? 'tsAdded' : (r.action === 'Failed' ? 'tsFailed' : '');
            const t = new Date(r.time);
            const when = isNaN(t) ? '' : t.toLocaleTimeString();
            return `<tr><td>${esc(when)}</td><td class="${cls}" title="${esc(r.detail)}">${esc(r.action)}</td>`
                + `<td>${esc(r.item || '')}</td><td class="tsPath">${esc(r.path)}</td><td>${esc(r.durationMs)} ms</td></tr>`;
        });
        $('tsRecent').innerHTML = rows.length ? rows.join('')
            : '<tr><td colspan="5" class="tsMuted">Nothing yet.</td></tr>';
    }

    function refreshStatus() {
        apiGet('TargetedScan/Status').then(renderRecent).catch(() => { /* keep last view */ });
    }

    $('TargetedScanForm').addEventListener('submit', (e) => {
        e.preventDefault();
        Dashboard.showLoadingMsg();
        const delay = parseInt($('tsDelay').value, 10);
        apiPost('TargetedScan/Configuration', {
            delaySeconds: Number.isFinite(delay) ? Math.max(0, Math.min(300, delay)) : 5,
            pathMappings: $('tsMappings').value,
            fallbackToLibraryMonitor: $('tsFallback').checked,
            removeMissingItems: $('tsRemove').checked,
        }).then(() => Dashboard.processPluginConfigurationUpdateResult())
            .catch(() => Dashboard.alert('Saving failed.'))
            .finally(() => Dashboard.hideLoadingMsg());
        return false;
    });

    $('tsTestBtn').addEventListener('click', () => {
        const p = $('tsTestPath').value.trim();
        if (!p) {
            return;
        }
        apiPost('TargetedScan/Paths', { paths: [p] })
            .then(() => { Dashboard.alert('Queued. The result appears under Recent activity.'); refreshStatus(); })
            .catch(() => Dashboard.alert('Could not queue that path.'));
    });

    view.addEventListener('viewshow', () => {
        loadConfig();
        refreshStatus();
        timer = setInterval(refreshStatus, 5000);
    });
    view.addEventListener('viewhide', () => {
        if (timer) {
            clearInterval(timer);
            timer = null;
        }
    });
}
