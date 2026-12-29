"""Runs in GitHub or Gitea Actions after a v* tag: release, zip, and the manifest branch.

Needs: GITHUB_SERVER_URL, GITHUB_REPOSITORY, GITHUB_REF_NAME, TOKEN. Optional: PUBLIC_URL (Gitea).
"""
import datetime, hashlib, json, os, pathlib, re, subprocess, sys, tempfile, urllib.error, urllib.request, uuid, zipfile

ROOT = pathlib.Path.cwd()
CSPROJ = ROOT / 'Jellyfin.Plugin.StashVFS' / 'Jellyfin.Plugin.StashVFS.csproj'
DLL = ROOT / 'dist' / 'Jellyfin.Plugin.StashVFS.dll'


def addresses(server, repo, public=''):
    """-> (is_github, API address, public download base, manifest URL)"""
    server = server.rstrip('/')
    if server == 'https://github.com':
        return (True, os.environ.get('API_URL') or 'https://api.github.com/repos/' + repo,
                'https://github.com/%s/releases/download' % repo,
                'https://raw.githubusercontent.com/%s/manifest/manifest.json' % repo)
    web = (public or server).rstrip('/')
    return (False, os.environ.get('API_URL') or '%s/api/v1/repos/%s' % (server, repo),
            '%s/%s/releases/download' % (web, repo),
            '%s/%s/raw/branch/manifest/manifest.json' % (web, repo))


def notes_for(version):
    text = (ROOT / 'CHANGELOG.md').read_text(encoding='utf-8').replace('\r\n', '\n')
    found = re.search(r'(?ms)^## %s[ \t]*$(.*?)(?=^## |\Z)' % re.escape(version), text)
    return found.group(1).strip() if found else 'StashVFS ' + version


def call(method, url, body=None, content_type='application/json'):
    request = urllib.request.Request(url, body, method=method, headers={
        'Authorization': 'token ' + os.environ['TOKEN'], 'User-Agent': 'StashVFS-release',
        'Content-Type': content_type})
    with urllib.request.urlopen(request, timeout=120) as reply:
        return json.loads(reply.read() or b'{}')


def release_for(api, tag, notes, version):
    try:
        return call('GET', '%s/releases/tags/%s' % (api, tag))
    except urllib.error.HTTPError as error:
        if error.code != 404:
            raise
    body = {'tag_name': tag, 'name': tag, 'body': notes, 'prerelease': version.startswith('0.')}
    return call('POST', api + '/releases', json.dumps(body).encode())


def attach(github, api, release, path):
    # A rerun replaces the file, so it always matches the checksum in the manifest
    for old in release.get('assets') or []:
        if old['name'] == path.name:
            prefix = '%s/releases' % api if github else '%s/releases/%s' % (api, release['id'])
            call('DELETE', '%s/assets/%s' % (prefix, old['id']))
    data = path.read_bytes()
    if github:
        url = release['upload_url'].split('{')[0] + '?name=' + path.name
        call('POST', url, data, 'application/octet-stream')
    else:
        edge = uuid.uuid4().hex
        head = ('--%s\r\nContent-Disposition: form-data; name="attachment"; filename="%s"\r\n'
                'Content-Type: application/octet-stream\r\n\r\n' % (edge, path.name)).encode()
        call('POST', '%s/releases/%s/assets?name=%s' % (api, release['id'], path.name),
             head + data + ('\r\n--%s--\r\n' % edge).encode(), 'multipart/form-data; boundary=' + edge)


def git(*args, cwd=ROOT, check=True):
    return subprocess.run(['git', *args], cwd=cwd, check=check, capture_output=True, text=True)


def open_manifest_branch(folder):
    if git('fetch', 'origin', 'manifest', check=False).returncode == 0:
        git('worktree', 'add', '-B', 'manifest', str(folder), 'FETCH_HEAD')
    else:
        git('worktree', 'add', '--detach', str(folder))
        git('checkout', '--orphan', 'manifest', cwd=folder)
        git('rm', '-rqf', '.', cwd=folder)


def plugin_list(path, github):
    """The branch's manifest, else the one older releases left on main, else a new one."""
    for source in (path, ROOT / ('manifest.json' if github else 'manifest-gitea.json')):
        if source.exists():
            return json.loads(source.read_text(encoding='utf-8-sig'))
    return [{'guid': '6f0c2b1e-8a4d-4f7a-9c53-2d1b7e90a4c8', 'name': 'StashVFS',
             'overview': 'Stash as one series library',
             'description': 'A virtual file system using Stash as the metadata source. '
                            'Inspired by Shokofin, Shoko, Stash and Jellyfin.Plugin.Stash.',
             'owner': 'baduserrr', 'category': 'Metadata', 'versions': []}]


def main():
    if '[local]' in git('log', '-1', '--pretty=%s').stdout:
        print('Released from the PC with -Local; nothing to do.')
        return
    version = re.search(r'<Version>([\d.]+)</Version>', CSPROJ.read_text(encoding='utf-8')).group(1)
    tag = os.environ['GITHUB_REF_NAME']
    if tag != 'v' + version:
        sys.exit('Tag %s does not match <Version>%s</Version>' % (tag, version))
    github, api, downloads, manifest_url = addresses(
        os.environ['GITHUB_SERVER_URL'], os.environ['GITHUB_REPOSITORY'], os.environ.get('PUBLIC_URL', ''))
    changes = notes_for(version)
    work = pathlib.Path(tempfile.mkdtemp())
    package = work / ('StashVFS_%s.zip' % version)
    with zipfile.ZipFile(package, 'w', zipfile.ZIP_DEFLATED) as archive:
        archive.write(DLL, DLL.name)

    body = '%s\n\n**Jellyfin repository URL:** `%s`' % (changes, manifest_url)
    release = release_for(api, tag, body, version)
    attach(github, api, release, package)

    # The manifest lives on its own branch, so main never changes behind your back
    branch = work / 'branch'
    open_manifest_branch(branch)
    manifest = branch / 'manifest.json'
    plugins = plugin_list(manifest, github)
    entry = {'version': version, 'changelog': changes, 'targetAbi': '12.4.0.0',
             'sourceUrl': '%s/%s/%s' % (downloads, tag, package.name),
             'checksum': hashlib.md5(package.read_bytes()).hexdigest(),
             'timestamp': datetime.datetime.now(datetime.timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ')}
    plugins[0]['versions'] = [entry] + [v for v in plugins[0]['versions'] if v['version'] != version]
    manifest.write_text(json.dumps(plugins, indent=2) + '\n', encoding='utf-8')
    (branch / 'README.md').write_text(
        '# StashVFS plugin repository\n\nAdd this in Jellyfin: Dashboard, Plugins, Repositories.\n\n'
        '    %s\n' % manifest_url, encoding='utf-8')
    git('add', 'manifest.json', 'README.md', cwd=branch)
    if git('diff', '--cached', '--quiet', cwd=branch, check=False).returncode:
        git('-c', 'user.name=release-bot', '-c', 'user.email=release-bot@localhost',
            'commit', '-qm', 'Manifest for ' + tag, cwd=branch)
        git('push', 'origin', 'HEAD:refs/heads/manifest', cwd=branch)
    attach(github, api, release, manifest)
    print('Released %s\nJellyfin repository URL: %s' % (tag, manifest_url))


if __name__ == '__main__':
    try:
        main()
    except urllib.error.HTTPError as error:
        sys.exit('HTTP %s from %s: %s' % (error.code, error.url, error.read().decode()[:500]))
    except subprocess.CalledProcessError as error:
        sys.exit('%s failed: %s' % (' '.join(error.cmd), error.stderr))
