// Helpers for the Release and Pages workflows.
//
//   node scripts/release.mjs check <version>           fail unless <version> can follow the latest release tag
//                                                      and HEAD contains that release
//   node scripts/release.mjs notes                     print release notes for the commits since that tag
//   node scripts/release.mjs site <out dir> [version]  copy docs/ and point version.json at the latest release;
//                                                      with [version], fail unless that is the latest release
import { execFileSync } from 'node:child_process';
import { cpSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { setTimeout as sleep } from 'node:timers/promises';
import { pathToFileURL } from 'node:url';

const REPO = '0Miles/soku-launcher';
const ASSET = 'SokuLauncher.zip';
const VERSION = /^(0|[1-9]\d*)(\.(0|[1-9]\d*)){3}$/;

const SECTIONS = [
    ['BREAKING CHANGES', (c) => c.breaking],
    ['Features', (c) => c.type === 'feat'],
    ['Bug Fixes', (c) => c.type === 'fix'],
    ['Performance Improvements', (c) => c.type === 'perf'],
];

function compareVersions(a, b) {
    const [x, y] = [a, b].map((version) => version.split('.').map(Number));
    const i = x.findIndex((part, index) => part !== y[index]);
    return i === -1 ? 0 : x[i] - y[i];
}

export function latestVersion(tags) {
    const versions = tags.filter((tag) => tag.startsWith('v')).map((tag) => tag.slice(1)).filter((v) => VERSION.test(v));
    if (versions.length === 0) throw new Error('No release tag like v2.4.2.0 found');
    return versions.sort(compareVersions).at(-1);
}

// 2.4.2.0 can be followed by 3.0.0.0, 2.5.0.0, 2.4.3.0 or 2.4.2.1. Anything else is taken for a typo: launchers
// only update to a higher version, so a wrong high number could not be taken back.
export function nextVersions(version) {
    const parts = version.split('.').map(Number);
    return parts.map((_, i) => parts.map((part, j) => (j < i ? part : j === i ? part + 1 : 0)).join('.'));
}

export function checkVersion(version, tags) {
    const latest = latestVersion(tags);
    const allowed = nextVersions(latest);
    if (!allowed.includes(version)) {
        throw new Error(`"${version}" cannot follow ${latest}. Use one of: ${allowed.join(', ')}`);
    }
}

// commits: [{ hash, subject, body }]
export function formatNotes(commits) {
    const parsed = commits.flatMap(({ hash, subject, body }) => {
        const match = /^(\w+)(?:\(([^)]*)\))?(!)?: *(.+)$/.exec(subject);
        if (!match) return [];
        const [, type, scope, bang, text] = match;
        const breaking = Boolean(bang) || /^BREAKING[ -]CHANGE: /m.test(body);
        const link = `[${hash.slice(0, 7)}](https://github.com/${REPO}/commit/${hash})`;
        return [{ type: type.toLowerCase(), breaking, line: `* ${scope ? `**${scope}:** ` : ''}${text} (${link})` }];
    });
    return SECTIONS.map(([title, belongs]) => [title, parsed.filter(belongs)])
        .filter(([, entries]) => entries.length > 0)
        .map(([title, entries]) => `### ${title}\n\n${entries.map((entry) => entry.line).join('\n')}`)
        .join('\n\n');
}

// Returns the entries of version.json with SokuLauncher pointing at the release. Other entries are untouched.
export function updateEntries(entries, release) {
    const version = release.tag_name.replace(/^v/, '');
    if (!VERSION.test(version)) throw new Error(`Unexpected release tag ${release.tag_name}`);
    const asset = release.assets.find((a) => a.name === ASSET && a.state === 'uploaded');
    if (!asset) throw new Error(`${release.tag_name} has no ${ASSET}`);
    if (!entries.some((entry) => entry.Name === 'SokuLauncher')) throw new Error('version.json has no SokuLauncher entry');
    // Older assets have no digest.
    const sha256 = /^sha256:([0-9a-f]{64})$/.exec(asset.digest)?.[1];
    return entries.map((entry) => {
        if (entry.Name !== 'SokuLauncher') return entry;
        const { Sha256: outdated, ...kept } = entry;
        return {
            ...kept,
            Notes: (release.body ?? '').replaceAll('\r\n', '\n').trim(),
            Version: version,
            DownloadUrl: asset.browser_download_url,
            DownloadLinks: [{ Type: 'Github', Url: asset.browser_download_url }],
            ...(sha256 && { Sha256: sha256 }),
        };
    });
}

const git = (...args) => execFileSync('git', args, { encoding: 'utf8', maxBuffer: 2 ** 26 });
const releaseTags = () => git('tag', '--list', 'v*').split('\n').filter(Boolean);

function check(version) {
    const tags = releaseTags();
    checkVersion(version, tags);
    // Otherwise re-running an old failed run could release older code under a higher version.
    const last = `v${latestVersion(tags)}`;
    if (git('rev-list', '--count', `HEAD..${last}`).trim() !== '0') {
        throw new Error(`This commit does not contain ${last}. Start a new run on main instead of re-running an old one`);
    }
}

function notes() {
    const last = `v${latestVersion(releaseTags())}`;
    const commits = git('log', '--no-merges', '--format=%H%x1f%s%x1f%b%x1e', `${last}..HEAD`)
        .split('\x1e').map((record) => record.trim()).filter(Boolean)
        .map((record) => {
            const [hash, subject, body = ''] = record.split('\x1f');
            return { hash, subject, body };
        });
    return formatNotes(commits) || `See the [commits since ${last}](https://github.com/${REPO}/compare/${last}...${git('rev-parse', 'HEAD').trim()}).`;
}

// GitHub can still answer with the previous release right after publishing.
async function retry(action, attempts = 10) {
    for (let attempt = 1; ; attempt++) {
        try {
            return await action();
        } catch (error) {
            if (attempt === attempts) throw error;
            console.error(`${error.message}; trying again`);
            await sleep(5000);
        }
    }
}

export async function getLatestRelease(expected) {
    const headers = { Accept: 'application/vnd.github+json', 'User-Agent': 'soku-launcher-release' };
    if (process.env.GITHUB_TOKEN) headers.Authorization = `Bearer ${process.env.GITHUB_TOKEN}`;
    const response = await fetch(`https://api.github.com/repos/${REPO}/releases/latest`, { headers });
    if (!response.ok) throw new Error(`GitHub API returned ${response.status}`);
    const release = await response.json();
    if (expected && release.tag_name !== `v${expected}`) {
        throw new Error(`The latest release is ${release.tag_name}, not v${expected}`);
    }
    return release;
}

async function site(outDir, expected) {
    const release = await retry(() => getLatestRelease(expected));
    const entries = updateEntries(JSON.parse(readFileSync(join('docs', 'version.json'), 'utf8')), release);
    const { Version, DownloadUrl, Sha256 } = entries.find((entry) => entry.Name === 'SokuLauncher');
    await retry(async () => {
        const response = await fetch(DownloadUrl, { method: 'HEAD' });
        if (!response.ok) throw new Error(`${DownloadUrl} returned ${response.status}`);
    });
    rmSync(outDir, { recursive: true, force: true });
    cpSync('docs', outDir, { recursive: true });
    writeFileSync(join(outDir, 'version.json'), JSON.stringify(entries, null, 4));
    console.log(`version.json: ${Version}, SHA-256: ${Sha256 ?? 'not available, launchers will not check the download'}`);
}

async function main([command, ...args]) {
    if (command === 'check' && args.length === 1) {
        check(args[0]);
        console.log(`${args[0]} can be released`);
    } else if (command === 'notes') {
        console.log(notes());
    } else if (command === 'site' && args[0]) {
        await site(args[0], args[1]);
    } else {
        throw new Error('Usage: release.mjs check <version> | notes | site <out dir> [version]');
    }
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
    try {
        await main(process.argv.slice(2));
    } catch (error) {
        console.error(process.env.GITHUB_ACTIONS ? `::error::${error.message}` : error.message);
        process.exitCode = 1;
    }
}
