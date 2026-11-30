(() => {
  let trackedVideo = null;
  let seekSeq = 0;
  let seekTimer = null;
  let lastUrl = location.href;
  let netflixMeta = null;

  function cleanText(val) {
    return typeof val === "string" ? val.replace(/\s+/g, " ").trim() : "";
  }

  function getBestFavIconUrl() {
    const link = document.querySelector(
      'link[rel="apple-touch-icon"], link[rel="icon"][sizes*="192"], link[rel="icon"][sizes*="128"], link[rel="icon"], link[rel="shortcut icon"]'
    );
    const href = link?.getAttribute("href");
    if (!href) return "";
    try {
      return new URL(href, location.href).href;
    } catch {
      return "";
    }
  }

  function findPrimaryVideo() {
    const ytMain = document.querySelector("video.html5-main-video");
    if (ytMain && (ytMain.readyState > 0 || ytMain.src)) {
      return ytMain;
    }

    const videos = Array.from(document.querySelectorAll("video"));
    if (videos.length === 0) return null;

    let best = null;
    let bestScore = -1;

    for (const v of videos) {
      const rect = v.getBoundingClientRect();
      if (rect.width < 40 || rect.height < 40) continue;
      let score = rect.width * rect.height;
      if (!v.paused && !v.ended) score += 10_000_000;
      if (isFinite(v.duration) && v.duration > 5) score += 1_000_000;
      if (score > bestScore) {
        bestScore = score;
        best = v;
      }
    }

    return best || videos[0];
  }

  function extractYouTubeMedia(video) {
    const path = location.pathname;
    if (!path.startsWith("/watch") && !path.startsWith("/shorts")) {
      return null;
    }

    const titleEl =
      document.querySelector("h1.ytd-watch-metadata yt-formatted-string") ||
      document.querySelector("h1.ytd-watch-metadata") ||
      document.querySelector("ytd-reel-video-renderer[is-active] h2");
    const rawDocTitle = cleanText(document.title).replace(/\s*-\s*YouTube$/i, "").trim();
    const title = cleanText(titleEl?.textContent || "") || rawDocTitle;

    const channelEl =
      document.querySelector("#owner #channel-name a") ||
      document.querySelector("ytd-video-owner-renderer #channel-name a") ||
      document.querySelector("ytd-channel-name a");
    const artist = cleanText(channelEl?.textContent || "");

    const liveBadge = document.querySelector(".ytp-live-badge");
    const isLive =
      (liveBadge && !liveBadge.hasAttribute("disabled") && liveBadge.offsetParent !== null) ||
      (video && !isFinite(video.duration) && video.readyState >= 1);

    return {
      title,
      artist,
      showTitle: "",
      episodeLabel: "",
      description: "",
      isPlaying: Boolean(video && !video.paused && !video.ended && video.readyState >= 2),
      isLive: Boolean(isLive),
      positionSeconds: video && isFinite(video.currentTime) ? video.currentTime : 0,
      durationSeconds: video && isFinite(video.duration) ? video.duration : 0,
      playbackRate: video?.playbackRate || 1,
      seekSeq
    };
  }

  function extractNetflixMedia(video) {
    const match = location.pathname.match(/\/watch\/(\d+)/);
    if (!match) {
      return null;
    }

    const watchId = match[1];
    const meta = netflixMeta && netflixMeta.watchId === watchId ? netflixMeta : null;
    const showTitle = cleanText(meta?.showTitle || "");
    const episodeLabel = cleanText(meta?.episodeLabel || "");
    const episodeTitle = cleanText(meta?.episodeTitle || "");
    const description = cleanText(meta?.description || "");
    const fallbackTitle = cleanText(document.title).replace(/\s*-\s*Netflix$/i, "").trim();

    return {
      title: episodeTitle || showTitle || fallbackTitle || "Netflix",
      artist: showTitle,
      showTitle: showTitle || fallbackTitle,
      episodeLabel,
      description,
      isPlaying: Boolean(video && !video.paused && !video.ended && video.readyState >= 2),
      isLive: false,
      positionSeconds: video && isFinite(video.currentTime) ? video.currentTime : 0,
      durationSeconds: video && isFinite(video.duration) ? video.duration : 0,
      playbackRate: video?.playbackRate || 1,
      seekSeq
    };
  }

  function extractGenericVideoMedia(video) {
    if (!video) return null;
    const hasDuration = isFinite(video.duration) && video.duration > 5;
    if (!hasDuration && video.paused) return null;

    return {
      title: cleanText(document.title),
      artist: "",
      showTitle: "",
      episodeLabel: "",
      description: "",
      isPlaying: !video.paused && !video.ended && video.readyState >= 2,
      isLive: !isFinite(video.duration) && video.readyState >= 1,
      positionSeconds: isFinite(video.currentTime) ? video.currentTime : 0,
      durationSeconds: isFinite(video.duration) ? video.duration : 0,
      playbackRate: video.playbackRate || 1,
      seekSeq
    };
  }

  function buildMediaPayload() {
    const host = location.hostname.toLowerCase();
    const video = findPrimaryVideo();

    if (host.includes("netflix.com")) {
      return extractNetflixMedia(video);
    }

    if (host.includes("youtube.com")) {
      return extractYouTubeMedia(video);
    }

    return extractGenericVideoMedia(video);
  }

  function sendState(reason) {
    try {
      const payload = {
        url: location.href,
        title: document.title || "",
        favIconUrl: getBestFavIconUrl(),
        media: buildMediaPayload(),
        reason
      };
      chrome.runtime.sendMessage({ type: "presence:update", payload }, () => {
        void chrome.runtime.lastError;
      });
    } catch {
      // Extension context may be invalidated during reload.
    }
  }

  function onVideoPlayOrPause(evt) {
    sendState(evt.type);
  }

  function onVideoSeeked() {
    seekSeq += 1;
    if (seekTimer) clearTimeout(seekTimer);
    seekTimer = setTimeout(() => {
      seekTimer = null;
      sendState("seeked");
    }, 200);
  }

  function onVideoMetaOrRate(evt) {
    sendState(evt.type);
  }

  function attachVideo(video) {
    if (trackedVideo === video) return;

    if (trackedVideo) {
      trackedVideo.removeEventListener("play", onVideoPlayOrPause);
      trackedVideo.removeEventListener("playing", onVideoPlayOrPause);
      trackedVideo.removeEventListener("pause", onVideoPlayOrPause);
      trackedVideo.removeEventListener("ended", onVideoPlayOrPause);
      trackedVideo.removeEventListener("seeked", onVideoSeeked);
      trackedVideo.removeEventListener("ratechange", onVideoMetaOrRate);
      trackedVideo.removeEventListener("durationchange", onVideoMetaOrRate);
      trackedVideo.removeEventListener("loadedmetadata", onVideoMetaOrRate);
    }

    trackedVideo = video;
    if (!video) return;

    video.addEventListener("play", onVideoPlayOrPause);
    video.addEventListener("playing", onVideoPlayOrPause);
    video.addEventListener("pause", onVideoPlayOrPause);
    video.addEventListener("ended", onVideoPlayOrPause);
    video.addEventListener("seeked", onVideoSeeked);
    video.addEventListener("ratechange", onVideoMetaOrRate);
    video.addEventListener("durationchange", onVideoMetaOrRate);
    video.addEventListener("loadedmetadata", onVideoMetaOrRate);
  }

  function checkDomAndNav() {
    const video = findPrimaryVideo();
    if (video && video !== trackedVideo) {
      attachVideo(video);
      sendState("video-attached");
    }

    if (location.href !== lastUrl) {
      lastUrl = location.href;
      netflixMeta = null;
      sendState("navigation");
    }
  }

  window.addEventListener("presence:netflix-meta", (evt) => {
    netflixMeta = evt.detail || null;
    sendState("netflix-meta");
  });

  document.addEventListener("visibilitychange", () => {
    if (document.visibilityState === "visible") {
      checkDomAndNav();
      sendState("visible");
    }
  });

  const observer = new MutationObserver(() => {
    const video = findPrimaryVideo();
    if (video && video !== trackedVideo) {
      attachVideo(video);
      sendState("video-detected");
    }
  });

  if (document.documentElement) {
    observer.observe(document.documentElement, { childList: true, subtree: true });
  }

  // Lightweight 12s heartbeat only when visible; playback events fire immediately above.
  setInterval(() => {
    checkDomAndNav();
    if (document.visibilityState === "visible") {
      sendState("heartbeat");
    }
  }, 12000);

  setInterval(checkDomAndNav, 1500);
  checkDomAndNav();
  sendState("init");
})();
