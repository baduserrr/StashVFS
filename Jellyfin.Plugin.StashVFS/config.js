// Kept out of config.html: Jellyfin translates ${...} in page HTML, which broke template literals
export default function (view) {
            const id = '6f0c2b1e-8a4d-4f7a-9c53-2d1b7e90a4c8';
            const keys = ['StashUrl', 'ApiKey', 'SpecialTag', 'ExtraTag', 'TrailerTag'];
            const checks = ['PerformerPosters', 'ScanAfterSync', 'StashOnlyArtists'];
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

            const status = text => el('Status').textContent = text;
            const tab = name => {
                page.querySelectorAll('[data-panel]').forEach(p => p.style.display = p.dataset.panel === name ? '' : 'none');
                page.querySelectorAll('[data-tab]').forEach(b => b.classList.toggle('on', b.dataset.tab === name));
                if (name === 'log') refreshLog().catch(fail('Loading the log'));
            };
            const busy = on => el('Libraries').querySelectorAll('button').forEach(b => b.disabled = on);
            const make = (tag, className, text) => {
                const e = document.createElement(tag);
                e.className = className;
                if (text) e.textContent = text;
                return e;
            };

            // Saves first, so the sync uses what is on screen
            const act = async (what, work) => {
                busy(true);
                try {
                    await save();
                    await work();
                } catch (e) {
                    status(what + ' failed. See the Log tab.');
                    await fail(what)(e);
                } finally {
                    busy(false);
                }
            };
            const run = async start => {
                status('Working...');
                await start();
                await follow();
                await loadLibraries();
                status('Finished. Details are in the Log tab.');
            };
            const convert = lib => act('Convert', async () => {
                status('Checking the library...');
                const p = await call('GET', `Libraries/${lib}/Preview`);
                const matched = field(p, 'Matched'), hidden = field(p, 'Hidden');
                if (!matched) return status('Stash knows none of the files in this library. Nothing changed.');
                if (!confirm(`${matched} videos will be in the VFS. ${hidden} unknown to Stash will be hidden. Watch history may not carry over. Continue?`)) return status('');
                await run(() => call('POST', `Libraries/${lib}/Enable`));
            });
            const restore = lib => act('Restore', async () => {
                if (!confirm('Put the original folders and metadata settings back?')) return;
                await call('POST', `Libraries/${lib}/Restore`);
                await loadLibraries();
                status('Original folders restored.');
            });

            const row = l => {
                const id = field(l, 'Id'), on = field(l, 'Enabled');
                const card = make('div', 'card2');
                const title = make('div', 'grow');
                title.append(make('div', '', field(l, 'Name')), make('div', 'badge2', on ? 'Using the Stash VFS' : 'Using its original folders'));
                const button = (text, style, click) => {
                    const b = make('button', 'emby-button raised ' + style, text);
                    b.type = 'button';
                    b.addEventListener('click', click);
                    card.append(b);
                };
                card.append(title);
                if (on) {
                    button('Sync now', 'button-submit', () => act('Sync', () => run(() => call('POST', 'Sync'))));
                    button('Restore library', '', () => restore(id));
                } else {
                    button('Convert to VFS', 'button-submit', () => convert(id));
                }
                return card;
            };
            const loadLibraries = () => call('GET', 'Libraries').then(list => {
                const supported = list.filter(l => field(l, 'Supported'));
                el('Libraries').replaceChildren(...(supported.length ? supported.map(row)
                    : [make('p', '', 'No Shows or mixed-content library found. Create one first.')]));
            });

            const form = () => {
                const c = {};
                keys.forEach(k => c[k] = el(k).value.trim());
                checks.forEach(k => c[k] = el(k).checked);
                return c;
            };
            const save = () => ApiClient.getPluginConfiguration(id)
                .then(c => ApiClient.updatePluginConfiguration(id, Object.assign(c, form())));

            page.addEventListener('viewshow', () => {
                ApiClient.getPluginConfiguration(id).then(c => {
                    keys.forEach(k => el(k).value = c[k] || '');
                    checks.forEach(k => el(k).checked = c[k]);
                }).catch(fail('Loading settings'));
                loadLibraries().catch(fail('Loading libraries'));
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
            el('MetadataButton').addEventListener('click', () => save().then(() => call('POST', 'Metadata'))
                .then(() => { tab('log'); return follow(); }).catch(fail('Metadata refresh')));
            el('RefreshLog').addEventListener('click', () => refreshLog().catch(fail('Loading the log')));
            page.querySelectorAll('[data-tab]').forEach(b => b.addEventListener('click', () => tab(b.dataset.tab)));
            tab('libraries');
}
