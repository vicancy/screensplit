const { test, before, after } = require('node:test');
const assert = require('node:assert/strict');
const { createHash } = require('node:crypto');
const { existsSync } = require('node:fs');
const { mkdtemp, mkdir, readFile, writeFile, copyFile, rm } = require('node:fs/promises');
const { tmpdir } = require('node:os');
const path = require('node:path');
const { pathToFileURL } = require('node:url');
const { spawnSync } = require('node:child_process');
const root = path.resolve(__dirname, '..');
const { name, version } = require('../package.json');
let workspace, tarball, gitSource, environment;

function npm(args, env = environment) {
  return spawnSync(process.execPath, [process.env.npm_execpath, ...args, '--no-audit', '--no-fund'], {
    cwd: root, env, encoding: 'utf8', windowsHide: true
  });
}

function succeeded(result) {
  assert.equal(result.status, 0, result.error?.message || `${result.stdout}\n${result.stderr}`);
  return result.stdout;
}

before(async () => {
  workspace = await mkdtemp(path.join(path.resolve(tmpdir()), 'ScreenSplit npm tests '));
  const fixture = path.join(workspace, 'fixture');
  await mkdir(fixture);
  await writeFile(path.join(fixture, 'ScreenSplit.exe'), 'test application');
  await writeFile(path.join(fixture, 'LICENSE'), 'test license');
  const archive = path.join(workspace, 'fixture.zip');
  succeeded(spawnSync('powershell.exe', ['-NoLogo', '-NoProfile', '-NonInteractive', '-Command',
    "$ErrorActionPreference = 'Stop'; Compress-Archive -Path (Join-Path $env:FIXTURE '*') -DestinationPath $env:ARCHIVE"
  ], { env: { ...process.env, FIXTURE: fixture, ARCHIVE: archive }, encoding: 'utf8', windowsHide: true }));

  const preload = path.join(workspace, 'mock-download.cjs');
  await writeFile(preload, `
    const { readFileSync } = require('node:fs');
    global.fetch = async url => {
      if (url === 'https://api.github.com/repos/vicancy/screensplit/releases/tags/v${version}') {
        return Response.json({ assets: [{ name: 'ScreenSplit-win-x64.zip',
          browser_download_url: 'https://example.test/screensplit.zip', digest: process.env.TEST_DIGEST }] });
      }
      if (url === 'https://example.test/screensplit.zip') return new Response(readFileSync(process.env.TEST_ARCHIVE));
      throw new Error('Unexpected download: ' + url);
    };
  `);
  environment = { ...process.env,
    NODE_OPTIONS: `${process.env.NODE_OPTIONS || ''} --require "${preload.replaceAll('\\', '/')}"`,
    TEST_ARCHIVE: archive,
    TEST_DIGEST: `sha256:${createHash('sha256').update(await readFile(archive)).digest('hex')}`,
    npm_config_cache: path.join(workspace, 'cache')
  };
  const [packed] = JSON.parse(succeeded(npm(['pack', '--json', '--ignore-scripts', '--pack-destination', workspace])));
  assert.deepEqual(packed.files.map(file => file.path).sort(),
    ['LICENSE', 'README.md', 'npm/cli.cjs', 'npm/install.cjs', 'package.json']);
  tarball = path.join(workspace, packed.filename);
  const repository = path.join(workspace, 'git repository');
  await mkdir(repository);
  for (const file of packed.files) {
    const destination = path.join(repository, file.path);
    await mkdir(path.dirname(destination), { recursive: true });
    await copyFile(path.join(root, file.path), destination);
  }
  for (const args of [
    ['init', '--quiet'], ['add', '.'],
    ['-c', 'user.name=Test', '-c', 'user.email=test@example.test', '-c', 'commit.gpgsign=false', 'commit', '--quiet', '-m', 'Test package']
  ]) succeeded(spawnSync('git', args, { cwd: repository, encoding: 'utf8', windowsHide: true }));
  gitSource = `git+${pathToFileURL(repository).href}`;
});

after(async () => {
  if (workspace) {
    assert.equal(path.dirname(workspace), path.resolve(tmpdir()));
    await rm(workspace, { recursive: true, force: true });
  }
});

test('npm installs and reinstalls from Git, lists the app, and removes its global command', async () => {
  const prefix = path.join(workspace, 'installed apps');
  for (let attempt = 0; attempt < 2; attempt++) {
    succeeded(npm(['install', '--global', '--install-links', '--prefix', prefix, '--offline', gitSource]));
  }
  const app = path.join(prefix, 'node_modules', '@vicancy', 'screensplit');
  assert.equal(await readFile(path.join(app, 'npm/app/ScreenSplit.exe'), 'utf8'), 'test application');
  assert.equal(await readFile(path.join(app, 'npm/app/LICENSE'), 'utf8'), 'test license');
  const output = succeeded(spawnSync('powershell.exe', ['-NoLogo', '-NoProfile', '-NonInteractive', '-Command',
    "$env:PATH = $env:TEST_PREFIX + ';' + $env:PATH; screensplit.cmd --version"
  ], { env: { ...process.env, TEST_PREFIX: prefix }, encoding: 'utf8', windowsHide: true }));
  assert.equal(output.trim(), version);
  const listed = JSON.parse(succeeded(npm(['list', '--global', '--prefix', prefix, '--depth=0', '--json'])));
  assert.equal(listed.dependencies[name].version, version);
  succeeded(npm(['uninstall', '--global', '--prefix', prefix, name]));
  assert.equal(existsSync(app), false);
  assert.equal(existsSync(path.join(prefix, 'screensplit.cmd')), false);
});

test('npm rejects a changed download before extracting the executable', () => {
  const prefix = path.join(workspace, 'rejected app');
  const result = npm(['install', '--global', '--prefix', prefix, '--offline', tarball],
    { ...environment, TEST_DIGEST: `sha256:${'0'.repeat(64)}` });
  assert.notEqual(result.status, 0);
  assert.match(result.stderr, /SHA-256 verification/);
  assert.equal(existsSync(path.join(prefix, 'node_modules/@vicancy/screensplit/npm/app/ScreenSplit.exe')), false);
});
