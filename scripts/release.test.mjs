import assert from 'node:assert/strict';
import { execFileSync, spawnSync } from 'node:child_process';
import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import { checkVersion, formatNotes, getLatestRelease, latestVersion, nextVersions, updateEntries } from './release.mjs';

const tags = ['v2.4.2.0', 'v2.4.10.0', 'v2.4.9.0', 'v2.5', 'v99.0.0', 'nightly', 'v9.9.9.9-beta', 'v9.09.0.0'];

test('latestVersion compares numbers and ignores other tags', () => {
    assert.equal(latestVersion(tags), '2.4.10.0');
    assert.throws(() => latestVersion(['nightly']), /No release tag/);
});

test('nextVersions raises one part and resets the rest', () => {
    assert.deepEqual(nextVersions('2.4.2.1'), ['3.0.0.0', '2.5.0.0', '2.4.3.0', '2.4.2.2']);
});

test('checkVersion accepts only a version that can follow the latest release', () => {
    for (const version of ['2.4.10.1', '2.4.11.0', '2.5.0.0', '3.0.0.0']) checkVersion(version, tags);
    for (const version of [
        '', '2.4.10.0', '2.4.9.1', '24.11.0.0', '2.4.12.0', '2.6.0.0', '2.5.1.0',
        '2.5.0', 'v2.5.0.0', ' 2.5.0.0', '2.05.0.0', '2.5.0.0\n', '2.5.0.0; calc', '$(id)',
    ]) {
        assert.throws(() => checkVersion(version, tags), /cannot follow 2\.4\.10\.0\. Use one of/, JSON.stringify(version));
    }
});

const commit = (subject, body = '', hash = 'e0974ce4e20f4fcb5c65b7fac1d75a8ae4561451') => ({ hash, subject, body });
const link = '([e0974ce](https://github.com/0Miles/soku-launcher/commit/e0974ce4e20f4fcb5c65b7fac1d75a8ae4561451))';

test('formatNotes groups commits like the existing releases do', () => {
    assert.equal(
        formatNotes([commit('fix: check archive'), commit('docs: readme'), commit('no type'), commit('feat(ui): add button'), commit('Fix: second'), commit('perf: faster')]),
        `### Features\n\n* **ui:** add button ${link}\n\n### Bug Fixes\n\n* check archive ${link}\n* second ${link}\n\n### Performance Improvements\n\n* faster ${link}`,
    );
});

test('formatNotes lists breaking changes of any type', () => {
    assert.match(formatNotes([commit('refactor!: new config')]), /^### BREAKING CHANGES\n\n\* new config/);
    assert.match(formatNotes([commit('chore: x', 'why\n\nBREAKING CHANGE: old files stop working')]), /^### BREAKING CHANGES/);
    assert.match(formatNotes([commit('chore: x', 'BREAKING-CHANGE: also valid')]), /^### BREAKING CHANGES/);
    assert.equal(formatNotes([commit('docs: x')]), '');
});

const entries = [
    { Name: 'SokuLauncher', Desc: 'kept', Notes: 'old', Version: '2.4.2.0', DownloadUrl: 'old', DownloadLinks: [], Compressed: true },
    { Name: 'Other', Version: '1.0' },
];
const asset = { name: 'SokuLauncher.zip', state: 'uploaded', browser_download_url: 'https://example.test/new.zip' };

test('updateEntries changes only the SokuLauncher entry', () => {
    const [launcher, other] = updateEntries(entries, { tag_name: 'v2.4.3.0', body: 'a\r\nb\r\n', assets: [asset] });
    assert.deepEqual(launcher, {
        Name: 'SokuLauncher', Desc: 'kept', Notes: 'a\nb', Version: '2.4.3.0', DownloadUrl: asset.browser_download_url,
        DownloadLinks: [{ Type: 'Github', Url: asset.browser_download_url }], Compressed: true,
    });
    assert.equal(other, entries[1]);
    assert.equal(updateEntries(entries, { tag_name: 'v2.4.3.0', body: null, assets: [asset] })[0].Notes, '');
});

test('updateEntries passes on the checksum that GitHub calculated for the zip', () => {
    const digest = 'c0ffee00'.repeat(8);
    const sha256 = (entry, value) => {
        const updated = updateEntries([entry], { tag_name: 'v2.4.3.0', assets: [{ ...asset, digest: value }] });
        return JSON.parse(JSON.stringify(updated))[0].Sha256;
    };
    assert.equal(sha256(entries[0], `sha256:${digest}`), digest);
    // Launchers refuse a zip that does not match, so without a usable digest nothing may be left of an older one.
    for (const value of [null, undefined, `sha512:${digest}${digest}`, 'sha256:']) {
        assert.equal(sha256({ ...entries[0], Sha256: 'old' }, value), undefined);
    }
});

test('updateEntries refuses a release that launchers could not install', () => {
    assert.throws(() => updateEntries(entries, { tag_name: 'v2.4.3.0', assets: [] }), /has no SokuLauncher\.zip/);
    assert.throws(() => updateEntries(entries, { tag_name: 'v2.4.3.0', assets: [{ ...asset, state: 'starter' }] }), /has no/);
    assert.throws(() => updateEntries(entries, { tag_name: 'v2.4.3.0', assets: [{ ...asset, name: 'other.zip' }] }), /has no/);
    assert.throws(() => updateEntries(entries, { tag_name: 'v2.4.3', assets: [asset] }), /Unexpected release tag/);
    assert.throws(() => updateEntries([entries[1]], { tag_name: 'v2.4.3.0', assets: [asset] }), /no SokuLauncher entry/);
});

test('getLatestRelease refuses an answer that is not the expected version', async (t) => {
    t.mock.method(globalThis, 'fetch', async () => Response.json({ tag_name: 'v2.4.2.0' }));
    assert.equal((await getLatestRelease('2.4.2.0')).tag_name, 'v2.4.2.0');
    assert.equal((await getLatestRelease()).tag_name, 'v2.4.2.0');
    await assert.rejects(getLatestRelease('2.4.3.0'), /latest release is v2\.4\.2\.0, not v2\.4\.3\.0/);
});

test('check and notes work from the tags and commits of the repository', (t) => {
    const cwd = mkdtempSync(join(tmpdir(), 'release-test-'));
    t.after(() => rmSync(cwd, { recursive: true, force: true }));
    const git = (...args) => execFileSync('git', ['-c', 'user.name=t', '-c', 'user.email=t@example.test', ...args], { cwd, encoding: 'utf8' });
    const commit = (message) => git('commit', '-q', '--allow-empty', '-m', message);
    const release = (...args) => spawnSync(process.execPath, [fileURLToPath(new URL('release.mjs', import.meta.url)), ...args], { cwd, encoding: 'utf8' });

    git('init', '-q', '-b', 'main');
    commit('feat: already released');
    git('tag', 'v2.4.2.0');
    commit('docs: readme');
    assert.match(release('notes').stdout, /^See the \[commits since v2\.4\.2\.0\]/);
    assert.equal(release('check', '2.5.0.0').status, 0);
    assert.equal(release('check', '2.4.2.0').status, 1);

    // 2.5.0.0 fails here, a fix is released as 2.4.3.0, and then the failed run is started again.
    git('branch', 'failed-run');
    git('checkout', '-q', '-b', 'topic');
    commit('fix: crash');
    git('checkout', '-q', 'main');
    git('merge', '-q', '--no-ff', '-m', 'fix: merge commits are not listed', 'topic');
    const notes = release('notes').stdout;
    assert.match(notes, /^### Bug Fixes\n\n\* crash \(/);
    assert.doesNotMatch(notes, /already released|merge commits/);
    git('tag', 'v2.4.3.0');
    assert.equal(release('check', '2.5.0.0').status, 0);
    git('checkout', '-q', 'failed-run');
    const refused = release('check', '2.5.0.0');
    assert.equal(refused.status, 1);
    assert.match(refused.stderr, /does not contain v2\.4\.3\.0/);
});
