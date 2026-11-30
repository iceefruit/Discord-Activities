const BRIDGE_URL = "http://127.0.0.1:49152/v1/browser-state";
const KEEPALIVE_ALARM = "presence-keepalive";

function detectBrowserProcess() {
  const ua = navigator.userAgent || "";
  if (ua.includes("Edg/")) return "msedge";
  if (ua.includes("OPR/")) return "opera";
  if (ua.includes("Vivaldi/")) return "vivaldi";
  if (navigator.brave) return "brave";
  if (ua.includes("Firefox/")) return "firefox";
  return "chrome";
}

const BROWSER_PROCESS = detectBrowserProcess();
let activeTabId = null;

async function postBridgeState(payload) {
  try {
    await fetch(BRIDGE_URL, {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify(payload)
    });
  } catch {
    // Presence desktop app is not running or bridge is disabled; silently ignore.
  }
}

async function reportTab(tab, mediaOverride = null) {
  if (!tab) return;

  // Strict privacy guard: never send URL, title, or media from Incognito/Private windows.
  if (tab.incognito) {
    await postBridgeState({
      browser: BROWSER_PROCESS,
      incognito: true
    });
    return;
  }

  const url = tab.url || tab.pendingUrl || "";
  if (!url) return;

  await postBridgeState({
    browser: BROWSER_PROCESS,
    incognito: false,
    url,
    title: tab.title || "",
    favIconUrl: tab.favIconUrl || "",
    media: mediaOverride
  });
}

async function syncActiveTab() {
  try {
    const tabs = await chrome.tabs.query({ active: true, lastFocusedWindow: true });
    if (tabs && tabs.length > 0) {
      activeTabId = tabs[0].id ?? null;
      await reportTab(tabs[0]);
    }
  } catch {
    // Ignore transient tab query errors.
  }
}

chrome.tabs.onActivated.addListener(async (info) => {
  activeTabId = info.tabId;
  try {
    const tab = await chrome.tabs.get(info.tabId);
    await reportTab(tab);
  } catch {
  }
});

chrome.tabs.onUpdated.addListener(async (tabId, changeInfo, tab) => {
  if (!tab.active) return;
  if (changeInfo.url || changeInfo.title || changeInfo.status === "complete") {
    activeTabId = tabId;
    await reportTab(tab);
  }
});

chrome.windows.onFocusChanged.addListener(async (windowId) => {
  if (windowId === chrome.windows.WINDOW_ID_NONE) return;
  await syncActiveTab();
});

chrome.runtime.onMessage.addListener((message, sender) => {
  if (!message || message.type !== "presence:update") return;
  const tab = sender?.tab;
  if (!tab) return;

  if (tab.incognito) {
    void postBridgeState({ browser: BROWSER_PROCESS, incognito: true });
    return;
  }

  if (!tab.active && tab.id !== activeTabId) {
    return;
  }

  const p = message.payload || {};
  void postBridgeState({
    browser: BROWSER_PROCESS,
    incognito: false,
    url: p.url || tab.url || "",
    title: p.title || tab.title || "",
    favIconUrl: p.favIconUrl || tab.favIconUrl || "",
    media: p.media || null
  });
});

chrome.alarms.create(KEEPALIVE_ALARM, { periodInMinutes: 0.5 });
chrome.alarms.onAlarm.addListener((alarm) => {
  if (alarm.name === KEEPALIVE_ALARM) {
    void syncActiveTab();
  }
});

chrome.runtime.onInstalled.addListener(() => {
  void syncActiveTab();
});

chrome.runtime.onStartup.addListener(() => {
  void syncActiveTab();
});

void syncActiveTab();
