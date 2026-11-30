#!/usr/bin/env node
const { spawn } = require('node:child_process');
const { existsSync } = require('node:fs');
const path = require('node:path');

if (process.argv.length === 3 && process.argv[2] === '--version') {
  console.log(require('../package.json').version);
} else {
  const executable = path.join(__dirname, 'app', 'ScreenSplit.exe');
  if (!existsSync(executable)) {
    console.error('ScreenSplit is not installed. Reinstall with npm install -g --install-links github:vicancy/screensplit and allow install scripts to run.');
    process.exitCode = 1;
  } else {
    const app = spawn(executable, process.argv.slice(2), { detached: true, stdio: 'ignore', windowsHide: true });
    app.once('error', error => {
      console.error(`Cannot start ScreenSplit: ${error.message}`);
      process.exitCode = 1;
    });
    app.once('spawn', () => app.unref());
  }
}
