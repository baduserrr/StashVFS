"""Runs in GitHub or Gitea Actions after a v* tag: release, zip, and the manifest on main.

Needs: GITHUB_SERVER_URL, GITHUB_REPOSITORY, GITHUB_REF_NAME, TOKEN. Optional: PUBLIC_URL (Gitea).
"""
import datetime, hashlib, json, os, pathlib, re, subprocess, sys, tempfile, urllib.error, urllib.request, uuid, zipfile

ROOT = pathlib.Path.cwd()
CSPROJ = ROOT / 'Jellyfin.Plugin.StashVFS' / 'Jellyfin.Plugin.StashVFS.csproj'
DLL = 'Jellyfin.Plugin.StashVFS.dll'
# Highest first: Jellyfin takes the first entry of a version whose targetAbi it satisfies
TARGETS = (('12', '12.0.0.0'), ('10.11', '10.11.0.0'), ('10.10', '10.10.0.0'))


def addresses(server, repo, public=''):
    """-> (is_github, API address, public download base, manifest URL)"""
    server = server.rstrip('/')
    if server == 'https://github.com':
        return (True, os.environ.get('API_URL') or 'https://api.github.com/repos/' + repo,
                'https://github.com/%s/releases/download' % repo,
                'https://raw.githubusercontent.com/%s/main/manifest.json' % repo)
    web = (public or server).rstrip('/')
    return (False, os.environ.get('API_URL') or '%s/api/v1/repos/%s' % (server, repo),
            '%s/%s/releases/download' % (web, repo),
            '%s/%s/raw/branch/main/manifest.json' % (web, repo))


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


def new_plugin():
    return [{'guid': '6f0c2b1e-8a4d-4f7a-9c53-2d1b7e90a4c8', 'name': 'StashVFS',
             'overview': 'Stash as one series library',
             'description': 'A virtual file system using Stash as the metadata source. '
                            'Inspired by Shokofin, Shoko, Stash and Jellyfin.Plugin.Stash.',
             'owner': 'baduserrr', 'category': 'Metadata', 'versions': []}]


def fill_url(text, url):
    """Puts this server's URL between the repo-url markers of a README."""
    block = '<!-- repo-url -->\n\n    %s\n\n<!-- /repo-url -->' % url
    return re.sub(r'<!-- repo-url -->.*?<!-- /repo-url -->', lambda _: block, text, flags=re.S)


def write_readme(folder, url):
    """Writes this server's URL into README.md. release.ps1 keeps the local copy on a merge conflict."""
    readme = folder / 'README.md'
    readme.write_text(fill_url(readme.read_text(encoding='utf-8'), url), encoding='utf-8')
    git('rm', '-q', '--ignore-unmatch', '.github/README.md', cwd=folder)
    return 'README.md'


# Manifests for older Jellyfin lines
SIDE = {'manifest-10.11.json': '10.11', 'manifest-10.10.json': '10.10'}


def line_of(entry):
    abi = entry.get('targetAbi') or ''
    return next((line for line in SIDE.values() if abi.startswith(line + '.')), None)


def side_versions(folder):
    found = []
    for file in SIDE:
        if (folder / file).exists():
            found += json.loads((folder / file).read_text(encoding='utf-8-sig'))[0]['versions']
    return found


def numbers(text):
    return [int(n) for n in text.split('.')]


def update_main(work, github, url, entries, tag):
    name = 'manifest.json'
    # Releases made while the manifest lived on its own branch are carried over
    had_branch = git('fetch', 'origin', 'manifest', check=False).returncode == 0
    old = json.loads(git('show', 'FETCH_HEAD:manifest.json').stdout) if had_branch else []
    for attempt in (1, 2, 3):
        folder = work / ('main%d' % attempt)
        git('fetch', 'origin', 'main')
        git('worktree', 'add', '--detach', str(folder), 'FETCH_HEAD')
        path = folder / name
        plugins = json.loads(path.read_text(encoding='utf-8-sig')) if path.exists() else new_plugin()
        # releases/ is gone from Git, so entries that downloaded from it are dropped
        versions = {(v['version'], v.get('targetAbi', '')): v
                    for v in (old[0]['versions'] if old else []) + plugins[0]['versions'] + side_versions(folder)
                    if '/main/releases/' not in v.get('sourceUrl', '')}
        versions.update({(e['version'], e['targetAbi']): e for e in entries})
        # A targetAbi is only a minimum, so Jellyfin 12 would also list the 10.x builds.
        # manifest.json holds Jellyfin 12; each older line has its own file.
        merged = sorted(versions.values(), reverse=True, key=lambda v: (
            numbers(v['version']), numbers(v.get('targetAbi') or '0')))
        written = []
        for file, line in [(name, None)] + list(SIDE.items()):
            entries_for = [v for v in merged if line_of(v) == line]
            if entries_for or line is None:
                plugins[0]['versions'] = entries_for
                (folder / file).write_text(json.dumps(plugins, indent=2) + '\n', encoding='utf-8')
                written.append(file)
        git('add', '-f', *written, write_readme(folder, url), cwd=folder)
        git('-c', 'user.name=release-bot', '-c', 'user.email=release-bot@localhost',
            'commit', '--allow-empty', '-qm', 'Manifest for ' + tag, cwd=folder)
        if git('push', 'origin', 'HEAD:refs/heads/main', cwd=folder, check=attempt == 3).returncode == 0:
            break
    if had_branch:
        git('push', 'origin', '--delete', 'manifest', check=False)
    return path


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
    builds = []
    for line, abi in TARGETS:
        dll = ROOT / 'dist' / line / DLL
        if not dll.exists():
            if line == '12':
                sys.exit('The Jellyfin 12 build is missing')
            print('::warning::No build for Jellyfin %s' % line)
            continue
        package = work / ('StashVFS_%s_jellyfin-%s.zip' % (version, line))
        with zipfile.ZipFile(package, 'w', zipfile.ZIP_DEFLATED) as archive:
            archive.write(dll, DLL)
        builds.append((package, abi))

    body = '%s\n\n**Jellyfin repository URL:** `%s`' % (changes, manifest_url)
    release = release_for(api, tag, body, version)
    entries = []
    for package, abi in builds:
        attach(github, api, release, package)
        entries.append({'version': version, 'changelog': changes, 'targetAbi': abi,
                        'sourceUrl': '%s/%s/%s' % (downloads, tag, package.name),
                        'checksum': hashlib.md5(package.read_bytes()).hexdigest(),
                        'timestamp': datetime.datetime.now(datetime.timezone.utc).strftime('%Y-%m-%dT%H:%M:%SZ')})

    manifest = update_main(work, github, manifest_url, entries, tag)
    attach(github, api, release, manifest)
    print('Released %s\nJellyfin repository URL: %s' % (tag, manifest_url))


if __name__ == '__main__':
    try:
        main()
    except urllib.error.HTTPError as error:
        sys.exit('HTTP %s from %s: %s' % (error.code, error.url, error.read().decode()[:500]))
    except subprocess.CalledProcessError as error:
        sys.exit('%s failed: %s' % (' '.join(error.cmd), error.stderr))