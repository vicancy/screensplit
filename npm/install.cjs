const { createHash, randomUUID } = require('node:crypto');
const { createReadStream, createWriteStream } = require('node:fs');
const { access, rm } = require('node:fs/promises');
const { tmpdir } = require('node:os');
const path = require('node:path');
const { Readable } = require('node:stream');
const { pipeline } = require('node:stream/promises');
const { execFileSync } = require('node:child_process');
const { version } = require('../package.json');

async function install() {
  if (process.platform !== 'win32' || process.arch !== 'x64') {
    throw new Error('ScreenSplit requires Windows x64.');
  }

  const response = await fetch(`https://api.github.com/repos/vicancy/screensplit/releases/tags/v${version}`, {
    headers: { 'User-Agent': 'ScreenSplit npm installer', Accept: 'application/vnd.github+json' },
    signal: AbortSignal.timeout(30_000)
  });
  if (!response.ok) throw new Error(`Cannot find release v${version} (HTTP ${response.status}).`);
  const release = await response.json();
  const asset = release.assets.find(item => item.name === 'ScreenSplit-win-x64.zip');
  if (!asset) throw new Error(`The download for v${version} is not available yet. Try again after the release finishes.`);

  const archive = path.join(tmpdir(), `screensplit-${randomUUID()}.zip`);
  const destination = path.join(__dirname, 'app');
  try {
    console.log(`Downloading ScreenSplit v${version}...`);
    const download = await fetch(asset.browser_download_url, { signal: AbortSignal.timeout(120_000) });
    if (!download.ok) throw new Error(`Download failed (HTTP ${download.status}).`);
    await pipeline(Readable.fromWeb(download.body), createWriteStream(archive));

    const hash = createHash('sha256');
    for await (const chunk of createReadStream(archive)) hash.update(chunk);
    if (asset.digest !== `sha256:${hash.digest('hex')}`) {
      throw new Error('The download failed SHA-256 verification. No files were installed.');
    }

    execFileSync('powershell.exe', ['-NoLogo', '-NoProfile', '-NonInteractive', '-Command',
      "$ErrorActionPreference = 'Stop'; Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Archive') -Force; Expand-Archive -LiteralPath $env:SCREENSPLIT_ARCHIVE -DestinationPath $env:SCREENSPLIT_DESTINATION -Force"
    ], {
      env: { ...process.env, SCREENSPLIT_ARCHIVE: archive, SCREENSPLIT_DESTINATION: destination },
      windowsHide: true,
      stdio: 'inherit'
    });
    await access(path.join(destination, 'ScreenSplit.exe'));
    console.log('ScreenSplit is installed. Run screensplit to open it.');
  } finally {
    await rm(archive, { force: true });
  }
}

install().catch(error => {
  console.error(`ScreenSplit installation failed: ${error.message}`);
  process.exitCode = 1;
});
