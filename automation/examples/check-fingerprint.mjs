// Example Isles Browser automation script:
// Run via: isles run automation/examples/check-fingerprint.mjs --profile <name-or-id>

export default async function ({ page, isles, expect }) {
  await page.goto('about:blank');

  const probe = await page.evaluate(() => ({
    webdriver: navigator.webdriver,
    userAgent: navigator.userAgent,
    languages: navigator.languages,
    timezone: Intl.DateTimeFormat().resolvedOptions().timeZone,
  }));

  // Verify Fury patch 0300 keeps navigator.webdriver false even while driven over CDP.
  expect(probe.webdriver).toBe(false);

  const shotPath = isles.artifactPath('fingerprint-probe.png');
  await page.screenshot({ path: shotPath });

  const observation = await isles.observe();
  return {
    driver: isles.session.driver,
    probe,
    pageUrl: observation.url,
    screenshot: shotPath,
  };
}
