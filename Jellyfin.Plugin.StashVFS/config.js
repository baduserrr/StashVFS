// Kept out of config.html: Jellyfin translates ${...} in page HTML, which broke template literals
export default function (view) {
            const id = '6f0c2b1e-8a4d-4f7a-9c53-2d1b7e90a4c8';
            const keys = ['StashUrl', 'ApiKey', 'SpecialTag', 'ExtraTag', 'TrailerTag'];
            const page = view;
            const el = k => page.querySelector('#' + k);
            const field = (o, n) => o[n] ?? o[n[0].toLowerCase() + n.slice(1)];
            const call = (type, url, body) => ApiClient.ajax({
                type, url: ApiClient.getUrl('StashVFS/' + url), data: body && JSON.stringify(body),
                contentType: body ? 'application/json' : undefined,
                dataType: type === 'GET' || body ? 'json' : undefined
            });
            const log = text => { el('Log').textContent += text + '\n'; el('Log').scrollTop = el('Log').scrollHeight; };
            // Shows what the server or the browser actually said
            const fail = what => async e => {
                let detail = e && e.message;
                if (e && e.status) detail = `HTTP ${e.status} ${e.text ? await e.text().catch(() => '') : ''}`;
                console.error('StashVFS', what, e);
                log(`${what} failed: ${detail || e}`);
            };
            const refreshLog = () => call('GET', 'Log').then(r => {
                el('Log').textContent = field(r, 'Lines').map(x => x + '\n').join('');
                el('Log').scrollTop = el('Log').scrollHeight;
                return field(r, 'Running');
            });
            const follow = async () => {
                for (let i = 0; i < 300; i++) {
                    await new Promise(done => setTimeout(done, 2000));
                    if (!await refreshLog() && i >= 3) return;
                }
            };

            let libraries = [];
            const selected = () => libraries.find(l => field(l, 'Id') === el('Library').value);
            const showLibrary = () => {
                const l = selected(), on = !!l && field(l, 'Enabled');
                el('RunButton').disabled = !l;
                el('RunButton').querySelector('span').textContent = on ? 'Run VFS' : 'Convert and run VFS';
                el('RestoreButton').style.display = on ? '' : 'none';
            };
            const loadLibraries = () => call('GET', 'Libraries').then(list => {
                libraries = list.filter(l => field(l, 'Supported'));
                const chosen = el('Library').value;
                el('Library').replaceChildren(...libraries.map(l => new Option(field(l, 'Name'), field(l, 'Id'))));
                if (libraries.some(l => field(l, 'Id') === chosen)) el('Library').value = chosen;
                showLibrary();
            });

            const form = () => {
                const c = {};
                keys.forEach(k => c[k] = el(k).value.trim());
                c.ScanAfterSync = el('ScanAfterSync').checked;
                return c;
            };
            const save = () => ApiClient.getPluginConfiguration(id)
                .then(c => ApiClient.updatePluginConfiguration(id, Object.assign(c, form())));

            page.addEventListener('viewshow', () => {
                ApiClient.getPluginConfiguration(id).then(c => {
                    keys.forEach(k => el(k).value = c[k] || '');
                    el('ScanAfterSync').checked = c.ScanAfterSync;
                }).catch(fail('Loading settings'));
                refreshLog().catch(fail('Loading the log')).then(loadLibraries).catch(fail('Loading libraries'));
            });
            el('stashVFSForm').addEventListener('submit', e => {
                e.preventDefault();
                save().then(Dashboard.processPluginConfigurationUpdateResult).catch(fail('Save'));
            });
            el('TestButton').addEventListener('click', () => {
                el('TestResult').textContent = 'Testing...';
                call('POST', 'Test', form()).then(list => el('TestResult').textContent = list.map(c =>
                    (field(c, 'Ok') ? 'OK   ' : 'FAIL ') + field(c, 'Name') + ': ' + field(c, 'Detail')).join('\n'))
                    .catch(e => { el('TestResult').textContent = 'Test failed, see the log below.'; return fail('Test')(e); });
            });
            el('Library').addEventListener('change', showLibrary);
            el('RunButton').addEventListener('click', async () => {
                const l = selected(), lib = field(l, 'Id');
                el('RunButton').disabled = true;
                try {
                    await save();
                    if (!field(l, 'Enabled')) {
                        log('Checking the library...');
                        const p = await call('GET', `Libraries/${lib}/Preview`);
                        const matched = field(p, 'Matched'), hidden = field(p, 'Hidden');
                        if (!matched) { log('Stash knows none of the files in this library. Nothing changed.'); return; }
                        if (!confirm(`${matched} videos will be in the VFS. ${hidden} unknown to Stash will be hidden. Watch history may not carry over. Continue?`)) return;
                        await call('POST', `Libraries/${lib}/Enable`);
                    } else {
                        await call('POST', 'Sync');
                    }
                    await follow();
                    await loadLibraries();
                } catch (e) {
                    await fail('Convert and run')(e);
                } finally {
                    el('RunButton').disabled = false;
                }
            });
            el('RestoreButton').addEventListener('click', () => call('POST', `Libraries/${el('Library').value}/Restore`)
                .then(refreshLog).then(loadLibraries).catch(fail('Restore')));
}
