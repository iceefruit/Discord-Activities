(() => {
  const apiCache = new Map();
  let lastWatchId = "";
  let lastSig = "";

  function getWatchId() {
    const m = location.pathname.match(/\/watch\/(\d+)/);
    return m ? m[1] : "";
  }

  function cleanText(val) {
    return typeof val === "string" ? val.replace(/\s+/g, " ").trim() : "";
  }

  function extractFromPlayerContext(watchId) {
    try {
      const playerState = window.netflix?.appContext?.state?.playerApp?.getState?.();
      const rawMeta = playerState?.videoPlayer?.videoMetadata?.[watchId];
      const meta = rawMeta?._video || rawMeta;
      if (!meta) return null;

      const showTitle = cleanText(meta.title || meta.showTitle || "");
      const numId = Number(watchId);

      if (Array.isArray(meta.seasons)) {
        for (const season of meta.seasons) {
          const sSeq = season.seq ?? season.seasonSeq;
          const episodes = season.episodes || [];
          for (const ep of episodes) {
            const epId = Number(ep.id ?? ep.episodeId);
            if (epId === numId) {
              const eSeq = ep.seq ?? ep.episodeSeq;
              const epLabel = sSeq && eSeq ? `S${sSeq}:E${eSeq}` : "";
              const epTitle = cleanText(ep.title || "");
              const desc = cleanText(ep.synopsis || ep.contextualSynopsis?.text || "");
              return {
                watchId,
                showTitle,
                episodeLabel: epLabel,
                episodeTitle: epTitle,
                description: desc,
                isMovie: false
              };
            }
          }
        }
      }

      const currentEp = meta.currentEpisode;
      if (currentEp) {
        return {
          watchId,
          showTitle,
          episodeLabel: cleanText(currentEp.episodeLabel || ""),
          episodeTitle: cleanText(currentEp.title || ""),
          description: cleanText(currentEp.synopsis || meta.synopsis || ""),
          isMovie: false
        };
      }

      if (showTitle || meta.synopsis) {
        return {
          watchId,
          showTitle,
          episodeLabel: "",
          episodeTitle: "",
          description: cleanText(meta.synopsis || ""),
          isMovie: meta.type === "movie"
        };
      }
    } catch {
      // Ignore Netflix internal structure changes.
    }
    return null;
  }

  function extractFromFalcorCache(watchId) {
    try {
      const videos = window.netflix?.falcorCache?.videos;
      const entry = videos?.[watchId];
      if (!entry) return null;

      const title = cleanText(entry.title?.value ?? entry.title ?? "");
      const synopsis = cleanText(
        entry.contextualSynopsis?.value?.text ??
        entry.synopsis?.value ??
        entry.synopsis ??
        ""
      );

      let showTitle = "";
      let episodeLabel = "";
      const summary = entry.summary?.value ?? entry.summary;
      if (summary && typeof summary === "object") {
        if (summary.season && summary.episode) {
          episodeLabel = `S${summary.season}:E${summary.episode}`;
        }
      }

      const ancestorRef = entry.ancestor?._refPath || entry.ancestor?.value;
      if (Array.isArray(ancestorRef) && ancestorRef.length >= 2 && videos?.[ancestorRef[1]]) {
        const showNode = videos[ancestorRef[1]];
        showTitle = cleanText(showNode.title?.value ?? showNode.title ?? "");
      }

      if (!title && !showTitle && !synopsis) return null;
      return {
        watchId,
        showTitle: showTitle || title,
        episodeLabel,
        episodeTitle: showTitle && title !== showTitle ? title : "",
        description: synopsis,
        isMovie: !showTitle || showTitle === title
      };
    } catch {
      return null;
    }
  }

  async function fetchMemberApiMetadata(watchId) {
    if (!watchId) return null;
    if (apiCache.has(watchId)) {
      return apiCache.get(watchId);
    }

    const promise = (async () => {
      try {
        const resp = await fetch(
          `/nq/website/memberapi/release/metadata?movieid=${encodeURIComponent(watchId)}`,
          { credentials: "include" }
        );
        if (!resp.ok) return null;
        const data = await resp.json();
        const video = data?.video;
        if (!video) return null;

        const showTitle = cleanText(video.title || "");
        const numId = Number(watchId);

        if (Array.isArray(video.seasons)) {
          for (const season of video.seasons) {
            const sSeq = season.seq;
            for (const ep of season.episodes || []) {
              if (Number(ep.id) === numId) {
                return {
                  watchId,
                  showTitle,
                  episodeLabel: sSeq && ep.seq ? `S${sSeq}:E${ep.seq}` : "",
                  episodeTitle: cleanText(ep.title || ""),
                  description: cleanText(ep.synopsis || ""),
                  isMovie: false
                };
              }
            }
          }
        }

        return {
          watchId,
          showTitle,
          episodeLabel: "",
          episodeTitle: "",
          description: cleanText(video.synopsis || ""),
          isMovie: video.type === "movie"
        };
      } catch {
        return null;
      }
    })();

    apiCache.set(watchId, promise);
    return promise;
  }

  function extractFromDom(watchId) {
    try {
      const titleEl = document.querySelector('[data-uia="video-title"]');
      let showTitle = "";
      let episodeLabel = "";
      let episodeTitle = "";

      if (titleEl) {
        const h4 = titleEl.querySelector("h4");
        const spans = Array.from(titleEl.querySelectorAll("span"))
          .map((s) => cleanText(s.textContent))
          .filter(Boolean);

        showTitle = cleanText(h4?.textContent || "");
        if (spans.length >= 2) {
          episodeLabel = spans[0];
          episodeTitle = spans.slice(1).join(" ");
        } else if (spans.length === 1) {
          if (/^S\d+[:\s]*E\d+/i.test(spans[0])) {
            episodeLabel = spans[0];
          } else {
            episodeTitle = spans[0];
          }
        }

        if (!showTitle && !episodeTitle) {
          showTitle = cleanText(titleEl.textContent);
        }
      }

      const synEl = document.querySelector('[data-uia="episode-synopsis"], [data-uia="synopsis"]');
      const metaDesc = document.querySelector('meta[name="description"]')?.getAttribute("content");
      const description = cleanText(synEl?.textContent || metaDesc || "");

      if (!showTitle && !episodeTitle && !description) {
        return null;
      }

      return {
        watchId,
        showTitle,
        episodeLabel,
        episodeTitle,
        description,
        isMovie: !episodeLabel && !episodeTitle
      };
    } catch {
      return null;
    }
  }

  function mergeMeta(primary, secondary) {
    if (!primary) return secondary;
    if (!secondary) return primary;
    return {
      watchId: primary.watchId || secondary.watchId,
      showTitle: primary.showTitle || secondary.showTitle,
      episodeLabel: primary.episodeLabel || secondary.episodeLabel,
      episodeTitle: primary.episodeTitle || secondary.episodeTitle,
      description: primary.description || secondary.description,
      isMovie: primary.isMovie && secondary.isMovie
    };
  }

  function emitMeta(meta) {
    if (!meta) return;
    const sig = JSON.stringify(meta);
    if (sig === lastSig) return;
    lastSig = sig;
    window.dispatchEvent(new CustomEvent("presence:netflix-meta", { detail: meta }));
  }

  async function refreshNetflixMeta() {
    const watchId = getWatchId();
    if (!watchId) {
      if (lastWatchId) {
        lastWatchId = "";
        lastSig = "";
        window.dispatchEvent(new CustomEvent("presence:netflix-meta", { detail: null }));
      }
      return;
    }

    if (watchId !== lastWatchId) {
      lastWatchId = watchId;
      lastSig = "";
    }

    let meta = mergeMeta(extractFromPlayerContext(watchId), extractFromFalcorCache(watchId));
    meta = mergeMeta(meta, extractFromDom(watchId));

    if (!meta || !meta.description || (!meta.isMovie && !meta.episodeTitle)) {
      const apiMeta = await fetchMemberApiMetadata(watchId);
      if (getWatchId() !== watchId) return;
      meta = mergeMeta(meta, apiMeta);
    }

    if (meta) {
      emitMeta(meta);
    }
  }

  const origPushState = history.pushState;
  history.pushState = function (...args) {
    const res = origPushState.apply(this, args);
    setTimeout(refreshNetflixMeta, 150);
    return res;
  };

  const origReplaceState = history.replaceState;
  history.replaceState = function (...args) {
    const res = origReplaceState.apply(this, args);
    setTimeout(refreshNetflixMeta, 150);
    return res;
  };

  window.addEventListener("popstate", () => setTimeout(refreshNetflixMeta, 150));
  setInterval(refreshNetflixMeta, 3000);
  setTimeout(refreshNetflixMeta, 400);
})();
