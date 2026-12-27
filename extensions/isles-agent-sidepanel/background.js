"use strict";

// The panel page talks to the native host itself (see sidepanel.js). This worker must not own that connection:
// Chrome stops an idle worker after about 30 seconds, which would silently cut the panel off.
if (chrome.sidePanel && typeof chrome.sidePanel.setPanelBehavior === "function") {
  chrome.sidePanel.setPanelBehavior({ openPanelOnActionClick: true }).catch(() => {});
}
