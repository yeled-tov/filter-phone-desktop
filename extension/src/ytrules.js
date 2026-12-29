// YouTube with approved channels only: what is taken out of the data YouTube sends to its own page. Pure functions
// on that data (JSON), changed in place. Everything that belongs to a channel which is not approved is removed; an
// item that does not say whose it is (mixes, Shorts in the feed) too, except on the page of an approved channel.

const CHANNEL = /^UC[\w-]{22}$/;
const CHANNEL_FIELDS = new Set(["browseId", "channelId", "externalChannelId", "ownerChannelId"]);

/** One video, playlist, channel or post in a list. */
const ITEMS = new Set([
  "lockupViewModel", "shortsLockupViewModel", "videoRenderer", "gridVideoRenderer", "compactVideoRenderer", "videoWithContextRenderer",
  "videoCardRenderer", "playlistVideoRenderer", "playlistPanelVideoRenderer", "endScreenVideoRenderer", "endScreenPlaylistRenderer",
  "playerOverlayAutoplayRenderer", "reelItemRenderer", "reelShelfItemRenderer", "playlistRenderer", "gridPlaylistRenderer",
  "compactPlaylistRenderer", "radioRenderer", "compactRadioRenderer", "compactStationRenderer", "channelRenderer", "gridChannelRenderer",
  "compactChannelRenderer", "channelVideoPlayerRenderer", "movieRenderer", "gridMovieRenderer", "compactMovieRenderer", "showRenderer",
  "gridShowRenderer", "watchCardCompactVideoRenderer", "universalWatchCardRenderer", "backstagePostThreadRenderer", "postRenderer",
  "sharedPostRenderer", "notificationRenderer",
]);

/** Removed only when it names a channel that is not approved (the channels in the side menu). */
const LINKS = new Set(["guideEntryRenderer"]);

/** Never shown: what strangers write, and advertisements. */
const NEVER = new Set([
  "commentThreadRenderer", "commentRenderer", "commentViewModel", "commentSimpleboxRenderer", "commentsEntryPointHeaderRenderer",
  "commentsEntryPointTeaserRenderer", "liveChatRenderer", "liveChatItemListRenderer", "conversationBar",
  "adSlotRenderer", "adPlacements", "adSlots", "playerAds", "inFeedAdLayoutRenderer", "displayAdRenderer",
  "searchPyvRenderer", "promotedVideoRenderer", "compactPromotedVideoRenderer", "promotedSparklesWebRenderer", "bannerPromoRenderer",
  "statementBannerRenderer", "mealbarPromoRenderer", "brandVideoShelfRenderer", "brandVideoSingletonRenderer", "merchandiseShelfRenderer",
  "ticketShelfRenderer",
]);

const isObject = (o) => typeof o === "object" && o !== null;

/** Every channel named anywhere inside. */
export function channelsIn(o, found = new Set()) {
  if (Array.isArray(o)) {
    o.forEach((x) => channelsIn(x, found));
  } else if (isObject(o)) {
    for (const key in o) {
      const v = o[key];
      if (typeof v === "string") {
        if (CHANNEL_FIELDS.has(key) && CHANNEL.test(v)) {
          found.add(v);
        }
      } else {
        channelsIn(v, found);
      }
    }
  }
  return found;
}

/** [own]: on the page of an approved channel. Elsewhere every channel of an item must be approved. */
function stays(name, item, ok, own) {
  const channels = [...channelsIn(item)];
  if (channels.length === 0) {
    return own || LINKS.has(name);
  }
  return own ? channels.some(ok) : channels.every(ok);
}

/** The item inside an entry of a list, also when it is wrapped (richItemRenderer > content > videoRenderer). */
function itemOf(entry, depth = 0) {
  for (const key in entry) {
    if ((ITEMS.has(key) || LINKS.has(key)) && isObject(entry[key])) {
      return [key, entry[key]];
    }
  }
  if (depth < 3) {
    for (const key in entry) {
      const inner = isObject(entry[key]) && !Array.isArray(entry[key]) ? itemOf(entry[key], depth + 1) : null;
      if (inner) {
        return inner;
      }
    }
  }
  return null;
}

/** Takes out of [o] whatever is not approved; a shelf that is left empty goes too. Returns [kept, seen] items. */
export function prune(o, ok, own = false) {
  let kept = 0;
  let seen = 0;
  if (Array.isArray(o)) {
    let n = 0;
    for (const entry of o) {
      if (isObject(entry) && !Array.isArray(entry)) {
        if (Object.keys(entry).some((k) => NEVER.has(k))) {
          continue;
        }
        const item = itemOf(entry);
        const inside = item && !stays(...item, ok, own) ? null : prune(entry, ok, own);
        const [k, s] = item ? [inside ? 1 : 0, 1] : inside;
        seen += s;
        if (s > 0 && k === 0) {
          continue;
        }
        kept += k;
      } else {
        prune(entry, ok, own);
      }
      o[n++] = entry;
    }
    o.length = n;
  } else if (isObject(o)) {
    for (const key of Object.keys(o)) {
      const v = o[key];
      if (NEVER.has(key)) {
        delete o[key];
        continue;
      }
      if (!isObject(v)) {
        continue;
      }
      if (ITEMS.has(key) || LINKS.has(key)) {
        seen++;
        if (!stays(key, v, ok, own)) {
          delete o[key];
          continue;
        }
        kept++;
      }
      const [k, s] = prune(v, ok, own);
      kept += k;
      seen += s;
    }
  }
  return [kept, seen];
}

/** Whose video the player was given: { video, channel, name }. */
export function playerOwner(player) {
  const details = player?.videoDetails;
  const micro = player?.microformat?.playerMicroformatRenderer;
  const channel = details?.channelId ?? micro?.externalChannelId;
  return {
    video: details?.videoId ?? micro?.externalVideoId ?? "",
    channel: CHANNEL.test(channel ?? "") ? channel : "",
    name: details?.author ?? micro?.ownerChannelName ?? "",
  };
}

function find(o, names) {
  if (!isObject(o)) {
    return null;
  }
  for (const key in o) {
    const hit = names.includes(key) && isObject(o[key]) ? o[key] : find(o[key], names);
    if (hit) {
      return hit;
    }
  }
  return null;
}

const textOf = (t) => t?.simpleText ?? t?.content ?? (t?.runs ?? []).map((r) => r.text).join("");

/** Whose video a watch page shows (the line under the player): { video, channel, name }, or null. */
export function watchOwner(data) {
  const next = data?.watchNextResponse ?? data;
  const video = next?.currentVideoEndpoint?.watchEndpoint?.videoId;
  const line = video ? find(next.contents, ["videoOwnerRenderer", "slimOwnerRenderer"]) : null;
  const [channel] = line ? channelsIn(line) : [];
  return channel ? { video, channel, name: textOf(line.title) } : null;
}

/** Whose page this is: { channel, name, paths } from the data of a channel's page, or null. */
export function pageOwner(data) {
  const meta = data?.metadata?.channelMetadataRenderer;
  if (!CHANNEL.test(meta?.externalId ?? "")) {
    return null;
  }
  const paths = [`/channel/${meta.externalId}`];
  for (const url of [meta.vanityChannelUrl, ...(meta.ownerUrls ?? [])]) {
    const path = /youtube\.com(\/[^?#]+)/.exec(url ?? "")?.[1];
    if (path) {
      paths.push(pathKey(path));
    }
  }
  return { channel: meta.externalId, name: meta.title ?? "", paths };
}

/** "/@Name/videos" -> "/@name", "/c/Name/about" -> "/c/name": the page of a channel, whatever the tab. */
export function pathKey(path) {
  let p = path;
  try {
    p = decodeURIComponent(path);
  } catch {
    // as it is
  }
  const m = /^\/(?:(@[^/]+)|(channel\/[^/]+)|((?:c|user)\/[^/]+))/.exec(p);
  return !m ? "" : m[2] ? `/${m[2]}` : `/${(m[1] ?? m[3]).toLowerCase()}`;
}

/** The video of an address: /watch?v=, /shorts/, /live/, /embed/. */
export function videoOf(url) {
  const u = new URL(url);
  return u.pathname === "/watch" ? (u.searchParams.get("v") ?? "") : (/^\/(?:shorts|live|embed|v)\/([\w-]{11})/.exec(u.pathname)?.[1] ?? "");
}

/** "Show more" on a channel's page is asked with a token that carries the channel. */
export function tokenChannel(token) {
  try {
    const text = atob(decodeURIComponent(token ?? "").replace(/-/g, "+").replace(/_/g, "/").replace(/=+$/, ""));
    return /UC[\w-]{22}/.exec(text.slice(0, 200))?.[0] ?? "";
  } catch {
    return "";
  }
}

/** Without "more": a page on which nothing is approved does not go on asking for ever. */
export function withoutMore(o) {
  if (Array.isArray(o)) {
    const rest = o.filter((x) => !x?.continuationItemRenderer);
    rest.forEach(withoutMore);
    o.splice(0, o.length, ...rest);
  } else if (isObject(o)) {
    Object.values(o).forEach(withoutMore);
  }
}

const TITLE = "הסרטון חסום: הערוץ לא מאושר";
const TEXT = "ביוטיוב המסונן נפתחים רק ערוצים מאושרים.";

/** The player's own "this video is not available", with our words. Nothing in it can be played. */
export function closedPlayer(player) {
  return {
    responseContext: player?.responseContext ?? {},
    playabilityStatus: {
      status: "ERROR",
      reason: TITLE,
      errorScreen: {
        playerInterstitialRenderer: { content: { interstitialViewModel: { title: { content: TITLE }, description: { content: TEXT } } } },
      },
    },
    videoDetails: { videoId: playerOwner(player).video },
  };
}

const playable = (player) => Boolean(player?.streamingData || player?.videoDetails?.channelId);

/** A player's data: as it is for an approved channel, closed for any other. closed(owner) is told about those. */
export function filterPlayer(player, ok, closed, open = () => {}) {
  if (!playable(player)) {
    prune(player, ok, true); // YouTube itself refuses the video (removed, private): its own message stays
    return player;
  }
  const owner = playerOwner(player);
  if (!owner.channel || !ok(owner.channel)) {
    closed(owner);
    return closedPlayer(player);
  }
  open(owner);
  prune(player, ok, true);
  return player;
}

/** Player data wherever it is inside another answer (get_watch, Shorts, older pages). */
function insidePlayers(o, ok, closed, open) {
  if (Array.isArray(o)) {
    o.forEach((x) => insidePlayers(x, ok, closed, open));
  } else if (isObject(o)) {
    for (const key of Object.keys(o)) {
      if (key === "playerResponse" && isObject(o[key])) {
        o[key] = filterPlayer(o[key], ok, closed, open);
      } else if (key !== "contents" && isObject(o[key])) {
        insidePlayers(o[key], ok, closed, open);
      }
    }
  }
}

/**
 * One answer of YouTube (also the data inside its pages): [kind] is the last part of the address after /youtubei/v1/,
 * [asked] what the page sent. seen.closed({ video | paths, channel, name }) hears about what was closed, seen.open(owner)
 * about a video that may play, seen.counted(kind, kept, more) how many items a search or a feed was left with ([more]:
 * the next part of the same list).
 */
export function filterAnswer(kind, data, ok, asked = null, seen = {}) {
  const { closed = () => {}, open = () => {}, counted = () => {} } = seen;
  if (!isObject(data)) {
    return data;
  }
  if (Array.isArray(data)) {
    return data.map((part) => filterAnswer(isObject(part) && "playabilityStatus" in part ? "player" : kind, part, ok, asked, seen));
  }
  if (kind === "player" || "playabilityStatus" in data || "videoDetails" in data) {
    return filterPlayer(data, ok, closed, open);
  }
  insidePlayers(data, ok, closed, open);
  if (Array.isArray(data.entries)) {
    data.entries = []; // the Shorts that follow: YouTube does not say whose they are
  }
  let own = false;
  const page = pageOwner(data);
  const channel = page?.channel || (CHANNEL.test(asked?.browseId ?? "") ? asked.browseId : tokenChannel(asked?.continuation));
  if (kind === "browse" && channel) {
    if (!ok(channel)) {
      closed({ channel, name: page?.name ?? "", paths: page?.paths ?? [`/channel/${channel}`] });
      return { responseContext: data.responseContext ?? {} };
    }
    own = true;
  }
  const owner = watchOwner(data);
  if (owner && !ok(owner.channel)) {
    closed(owner);
  }
  const [kept] = prune(data, ok, own);
  if (!own && (kind === "search" || kind === "browse")) {
    counted(kind, kept, Boolean(asked?.continuation), data);
  }
  return data;
}
