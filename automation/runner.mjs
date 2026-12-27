// MIT License - Copyright (c) 2026 Isles Browser Contributors
// Executes a user automation script against an Isles Browser profile via local CDP and writes a structured receipt.json.

import fs from 'node:fs/promises';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { connectIsles, expect } from './isles-runtime.mjs';

/**
 * Convert the script's return value to plain JSON data. BigInt becomes a string and circular references are cut,
 * because JSON.stringify would throw on them and a finished run would lose its receipt.
 * @param {unknown} value
 */
function toPlainResult(value) {
  const ancestors = [];
  const json = JSON.stringify(value, function (key, item) {
    if (typeof item === 'bigint') {
      return item.toString();
    }
    if (typeof item !== 'object' || item === null) {
      return item;
    }
    // `this` is the object that holds `key`: forget everything below it before looking for a cycle.
    while (ancestors.length > 0 && ancestors.at(-1) !== this) {
      ancestors.pop();
    }
    if (ancestors.includes(item)) {
      return '[Circular]';
    }
    ancestors.push(item);
    return item;
  });
  return json === undefined ? null : JSON.parse(json);
}

async function main() {
  const scriptArg = process.argv[2];
  if (!scriptArg) {
    console.error('Usage: node runner.mjs <script.mjs>');
    process.exitCode = 2;
    return;
  }

  const scriptPath = path.resolve(scriptArg);
  const artifactsDir = path.resolve(process.env.ISLES_ARTIFACTS_DIR || process.cwd());
  await fs.mkdir(artifactsDir, { recursive: true });
  const receiptPath = path.join(artifactsDir, 'receipt.json');

  const startedAt = new Date().toISOString();
  const startMs = Date.now();
  let runtime = null;

  const receipt = {
    ok: false,
    script: scriptPath,
    profileId: process.env.ISLES_PROFILE_ID || null,
    driver: null,
    startedAt,
    finishedAt: null,
    durationMs: 0,
    result: null,
    artifacts: [],
    error: null,
  };

  try {
    runtime = await connectIsles({ artifactsDir, scriptPath });
    receipt.driver = runtime.isles.session.driver;

    const userModule = await import(pathToFileURL(scriptPath).href);
    const entry = typeof userModule.default === 'function'
      ? userModule.default
      : typeof userModule.run === 'function'
        ? userModule.run
        : null;

    if (!entry) {
      throw new Error(`Automation script '${scriptPath}' must export a default async function or named 'run' function.`);
    }

    const result = await entry({
      page: runtime.page,
      context: runtime.context,
      browser: runtime.browser,
      isles: runtime.isles,
      expect,
    });

    receipt.result = toPlainResult(result);
    receipt.ok = true;
    receipt.artifacts = runtime.isles.getRecordedArtifacts();
  } catch (err) {
    receipt.ok = false;
    receipt.error = err instanceof Error ? err.message : String(err);
    if (runtime) {
      receipt.artifacts = runtime.isles.getRecordedArtifacts();
    }
    process.exitCode = 1;
  } finally {
    if (runtime) {
      try {
        await runtime.dispose();
      } catch {
        // Ignore teardown errors on already-closed sockets.
      }
    }
    receipt.finishedAt = new Date().toISOString();
    receipt.durationMs = Date.now() - startMs;
    await fs.writeFile(receiptPath, JSON.stringify(receipt, null, 2), 'utf8');
    console.log(JSON.stringify(receipt));
  }
}

await main();
