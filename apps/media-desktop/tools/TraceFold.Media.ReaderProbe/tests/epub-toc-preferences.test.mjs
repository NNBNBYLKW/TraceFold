import assert from "node:assert/strict";
import fs from "node:fs";
import path from "node:path";
import vm from "node:vm";
import { fileURLToPath } from "node:url";
import { flattenToc, renderToc } from "../web/toc.js";

const here = path.dirname(fileURLToPath(import.meta.url));
const root = path.resolve(here, "../../../../..");
const epubPath = path.join(
  root,
  "apps/media-desktop/tools/TraceFold.Media.ReaderProbe/web/epub.js",
);

const toc = [
  {
    href: "EPUB/chapter01.xhtml#p001",
    title: "第1章",
    children: [
      {
        href: "EPUB/chapter01.xhtml#p003",
        title: "第1章 中段",
        children: [],
      },
    ],
  },
  {
    href: "EPUB/chapter02.xhtml#p001",
    title: "第2章",
    children: [],
  },
];

assert.deepEqual(
  flattenToc(toc).map(({ depth, title, href }) => ({ depth, title, href })),
  [
    { depth: 0, title: "第1章", href: "EPUB/chapter01.xhtml#p001" },
    { depth: 1, title: "第1章 中段", href: "EPUB/chapter01.xhtml#p003" },
    { depth: 0, title: "第2章", href: "EPUB/chapter02.xhtml#p001" },
  ],
);

function createElement(tag) {
  return {
    tag,
    children: [],
    dataset: {},
    attributes: {},
    className: "",
    textContent: "",
    type: "",
    append(...values) {
      this.children.push(...values);
    },
    replaceChildren(...values) {
      this.children = [...values];
    },
    setAttribute(name, value) {
      this.attributes[name] = value;
    },
  };
}

const fakeDocument = {
  createElement,
};
const container = createElement("div");
let activated = null;
const flat = renderToc(container, toc, (item) => (activated = item), fakeDocument);
assert.equal(flat.length, 3);
const buttons = [];
const visit = (node) => {
  if (node.tag === "button") buttons.push(node);
  for (const child of node.children ?? []) visit(child);
};
visit(container);
assert.deepEqual(
  buttons.map((button) => ({
    label: button.attributes["aria-label"],
    href: button.dataset.href,
  })),
  [
    {
      label: "第1章, EPUB/chapter01.xhtml#p001",
      href: "EPUB/chapter01.xhtml#p001",
    },
    {
      label: "第1章 中段, EPUB/chapter01.xhtml#p003",
      href: "EPUB/chapter01.xhtml#p003",
    },
    {
      label: "第2章, EPUB/chapter02.xhtml#p001",
      href: "EPUB/chapter02.xhtml#p001",
    },
  ],
);
buttons[1].onclick();
assert.deepEqual(activated, {
  title: "第1章 中段",
  href: "EPUB/chapter01.xhtml#p003",
});

const context = vm.createContext({URL, console, setTimeout, clearTimeout});

class FakeLocator {
  constructor(value) {
    this.value = value;
  }
  serialize() {
    return this.value;
  }
  get href() {
    return this.value.href;
  }
  get locations() {
    return this.value.locations;
  }
}
class FakeLink {
  constructor(value) {
    this.value = value;
  }
}
const positions = [
  {
    href: "EPUB/chapter01.xhtml",
    type: "application/xhtml+xml",
    locations: {fragments: ["p001"], position: 1, progression: 0},
  },
  {
    href: "EPUB/chapter01.xhtml",
    type: "application/xhtml+xml",
    locations: {fragments: ["p002"], position: 2, progression: 0.1},
  },
  {
    href: "EPUB/chapter01.xhtml",
    type: "application/xhtml+xml",
    locations: {fragments: ["p003"], position: 3, progression: 0.2},
  },
  {
    href: "EPUB/chapter02.xhtml",
    type: "application/xhtml+xml",
    locations: {fragments: ["p001"], position: 4, progression: 0.8},
  },
].map((value) => new FakeLocator(value));

class FakeHttpFetcher {
  get(link) {
    assert.equal(link.value.href, "manifest.json");
    return {
      readAsJSON: async () => ({
        readingOrder: [
          {href: "EPUB/chapter01.xhtml"},
          {href: "EPUB/chapter02.xhtml"},
        ],
        toc,
      }),
    };
  }
  close() {}
}
class FakeManifest {
  static deserialize(value) {
    assert.equal(value.readingOrder.length, 2);
    return {setSelfLink() {}};
  }
}
class FakePublication {
  async positionsFromManifest() {
    return positions;
  }
}
class FakeEpubPreferences {
  constructor(value) {
    this.value = value;
  }
}
function fakeRect(x, y, width, height) {
  return {
    x,
    y,
    left: x,
    top: y,
    right: x + width,
    bottom: y + height,
    width,
    height,
    toJSON() {
      return this;
    },
  };
}
function createExactFrameLayout(href, fragment = "p003") {
  const state = {
    frameRect: fakeRect(0, 0, 600, 400),
    frameClientRects: null,
    frameVisibility: "visible",
    anchorRect: fakeRect(100, 140, 240, 32),
    anchorClientRects: null,
    anchorVisibility: "visible",
    anchorPresent: true,
    attached: true,
    current: true,
    animationFrames: new Map(),
    canceledAnimationFrames: [],
    nextAnimationFrame: 1,
  };
  const getComputedStyle = (element) => ({
    display: element.computedDisplay ?? "block",
    visibility: element.computedVisibility ?? "visible",
    opacity: element.computedOpacity ?? "1",
  });
  const innerDocument = {
    defaultView: {getComputedStyle},
  };
  let surface;
  const anchor = {
    hidden: false,
    style: {},
    ownerDocument: innerDocument,
    parentElement: null,
    getAttribute(name) {
      return name === "aria-hidden" && this.ariaHidden === "true" ? "true" : null;
    },
    get computedVisibility() {
      return state.anchorVisibility;
    },
    getBoundingClientRect: () => state.anchorRect,
    getClientRects: () => state.anchorClientRects
      ?? (state.anchorRect.width > 0 && state.anchorRect.height > 0
        ? [state.anchorRect]
        : []),
  };
  innerDocument.getElementById = (id) =>
    state.anchorPresent && id === fragment ? anchor : null;
  innerDocument.getElementsByName = () => [];
  const outerView = {
    getComputedStyle,
    requestAnimationFrame: (callback) => {
      const id = state.nextAnimationFrame++;
      state.animationFrames.set(id, callback);
      return id;
    },
    cancelAnimationFrame: (id) => {
      if (state.animationFrames.delete(id)) state.canceledAnimationFrames.push(id);
    },
  };
  const outerDocument = {defaultView: outerView};
  const iframe = {
    hidden: false,
    style: {},
    ownerDocument: outerDocument,
    parentElement: null,
    getBoundingClientRect: () => state.frameRect,
    getClientRects: () => state.frameClientRects
      ?? (state.frameRect.width > 0 && state.frameRect.height > 0
        ? [state.frameRect]
        : []),
    getAttribute(name) {
      return name === "aria-hidden" && this.ariaHidden === "true" ? "true" : null;
    },
    contentWindow: {
      document: innerDocument,
    },
    get computedVisibility() {
      return state.frameVisibility;
    },
  };
  surface = {
    hidden: false,
    style: {},
    ownerDocument: outerDocument,
    parentElement: null,
    getAttribute: () => null,
    contains: (value) => state.attached && value === iframe,
    getBoundingClientRect: () => fakeRect(0, 0, 600, 400),
  };
  if (state.attached) iframe.parentElement = surface;
  const frame = {
    source: `blob:${href}`,
    iframe,
  };
  const pool = {
    currentFrames: state.current ? [frame] : [],
    _frameFor: (candidateHref) => candidateHref === href ? frame : undefined,
  };
  return {
    state,
    surface,
    iframe,
    anchor,
    frame,
    pool,
    runNextAnimationFrame() {
      const next = state.animationFrames.entries().next();
      if (next.done) return false;
      const [id, callback] = next.value;
      state.animationFrames.delete(id);
      callback(performance.now());
      return true;
    },
  };
}
function installExactFrameLayout(reader, href, fragment = "p003") {
  const layout = createExactFrameLayout(href, fragment);
  reader.surface = layout.surface;
  reader.navigator.pool = layout.pool;
  return layout;
}
function legacyLocatorOnlyTocMatch(target, actual) {
  const expected = target?.readium ?? target;
  const observed = actual?.readium ?? actual;
  return expected?.href === observed?.href
    && expected?.locations?.position === observed?.locations?.position
    && expected?.locations?.progression === observed?.locations?.progression;
}
class FakeEpubNavigator {
  constructor(_surface, _publication, listeners, navigatorPositions, initial) {
    this.listeners = listeners;
    this.positions = navigatorPositions;
    this.currentLocator = initial ?? navigatorPositions[0];
    this.layout = "paged";
    this.preferenceCalls = [];
    this.goCalls = [];
    this.viewport = {
      readingOrder: [this.currentLocator.href],
      progressions: new Map(),
      positions: null,
    };
    this.emitObservations = true;
    this.visibleFragmentOverride = null;
    this.emitPreferenceObservation = false;
    this.preferenceObservationTarget = null;
    this.rejectNextGo = false;
    this.emitObservationBeforeReject = false;
    this.observationDelayMs = 5;
    this.deferredGoCallbacks = null;
    this.beforeGoAccepted = null;
  }
  async load() {
    return true;
  }
  async go(locator, _animated, callback) {
    this.goCalls.push(locator.value);
    const href = locator.value.href.split("#")[0];
    this.currentLocator =
      this.positions.find((position) => position.href === href) ?? locator;
    if (this.rejectNextGo) {
      if (this.emitObservationBeforeReject) this.emitTargetViewport(locator);
      this.rejectNextGo = false;
      this.emitObservationBeforeReject = false;
      callback(false);
      return;
    }
    if (this.deferredGoCallbacks) {
      this.deferredGoCallbacks.push({callback, locator});
      return;
    }
    this.beforeGoAccepted?.(locator);
    callback(true);
    if (this.emitObservations) {
      setTimeout(() => this.emitTargetViewport(locator), this.observationDelayMs);
    }
  }
  emitTargetViewport(locator) {
    const href = locator.value.href.split("#")[0];
    const targetFragments = locator.value.locations?.fragments ?? [];
    const overridePosition = this.visibleFragmentOverride
      ? this.positions.find(
          (position) =>
            position.href === href &&
            (position.locations?.fragments ?? []).includes(
              this.visibleFragmentOverride,
            ),
        )
      : null;
    const targetProgression =
      overridePosition?.locations?.progression ??
      locator.value.locations?.progression ??
      0;
    const start = Math.max(0, targetProgression - 0.03);
    const end = Math.min(1, targetProgression + 0.04);
    const visibleFragments = this.visibleFragmentOverride
      ? [this.visibleFragmentOverride]
      : targetFragments;
    const range = {
      start,
      end,
      fragmentId: visibleFragments[0],
      visibleFragmentIds: visibleFragments,
    };
    const progressionAfterReflow = Math.min(
      1,
      targetProgression + 0.003,
    );
    this.currentLocator = new FakeLocator({
      ...locator.value,
      locations: {
        ...locator.value.locations,
        progression: progressionAfterReflow,
      },
    });
    this.viewport = {
      readingOrder: [href],
      progressions: new Map([[href, range]]),
      positions: overridePosition
        ? [overridePosition.locations.position]
        : locator.value.locations?.position === undefined
          ? null
          : [locator.value.locations.position],
    };
    this.listeners.viewportChanged(this.viewport);
    this.listeners.positionChanged(this.currentLocator);
  }
  goForward(_animated, callback) {
    callback(true);
  }
  goBackward(_animated, callback) {
    callback(true);
  }
  async submitPreferences(preferences) {
    this.preferenceCalls.push(preferences.value);
    this.currentLocator = this.positions[0];
    this.layout = preferences.value.scroll ? "scroll" : "paged";
    if (this.emitPreferenceObservation) {
      this.emitTargetViewport(this.preferenceObservationTarget);
    }
  }
  async destroy() {}
}

const stub = new vm.SyntheticModule(
  [
    "EpubNavigator",
    "EpubPreferences",
    "HttpFetcher",
    "Link",
    "Locator",
    "Manifest",
    "Publication",
  ],
  function () {
    this.setExport("EpubNavigator", FakeEpubNavigator);
    this.setExport("EpubPreferences", FakeEpubPreferences);
    this.setExport("HttpFetcher", FakeHttpFetcher);
    this.setExport("Link", FakeLink);
    this.setExport("Locator", {
      deserialize: (value) => new FakeLocator(value),
    });
    this.setExport("Manifest", FakeManifest);
    this.setExport("Publication", FakePublication);
  },
  {context, identifier: "stub-readium"},
);

const source = fs.readFileSync(epubPath, "utf8");
const module = new vm.SourceTextModule(source, {
  context,
  identifier: epubPath,
});
await module.link((specifier) => {
  if (specifier === "/vendor/readium.js") return stub;
  throw new Error(`Unexpected EPUB import: ${specifier}`);
});
await module.evaluate();

const EpubReader = module.namespace.EpubReader;
const fixture = {
  id: "epub-nested",
  version: "a".repeat(64),
  type: "epub",
  url: `https://book.test/${"a".repeat(16)}/manifest.json`,
};
const reader = new EpubReader(createExactFrameLayout("EPUB/chapter01.xhtml").surface, fixture, () => {}, () => {});
reader.targetObservationTimeoutMs = 50;
const opened = await reader.open();
assert.equal(JSON.stringify(opened.toc), JSON.stringify(toc));

const exactLayout = installExactFrameLayout(reader, "EPUB/chapter01.xhtml");
reader.navigator.emitObservations = false;
const target = await reader.goToc({
  title: "第1章 中段",
  href: "EPUB/chapter01.xhtml#p003",
});
assert.equal(target.matched, true, JSON.stringify(target));
assert.equal(target.requestAccepted, true);
assert.equal(target.observation.status, "ConfirmedVisible");
assert.equal(target.observation.source, "active-frame-anchor-visible");
assert.equal(target.actual.readium.href, "EPUB/chapter01.xhtml");
assert.equal(
  JSON.stringify(target.actual.readium.locations.fragments),
  JSON.stringify(["p001"]),
);
assert.equal(target.observation.evidence.requestedHref, "EPUB/chapter01.xhtml");
assert.equal(
  JSON.stringify(target.observation.evidence.requestedFragments),
  JSON.stringify(["p003"]),
);
assert.equal(target.observation.evidence.exactFrameCurrent, true);
assert.equal(target.observation.evidence.anchorId, "p003");
assert.equal(target.observation.evidence.anchorVisible, true);
assert.equal(
  legacyLocatorOnlyTocMatch(target.target, target.actual),
  false,
);
assert.equal(
  target.observation.legacyLocatorEqualityRequired,
  false,
);
assert.equal(reader.navigator.goCalls.length, 1);

reader.navigator.beforeGoAccepted = () => {
  reader.navigator.listeners.viewportChanged(reader.navigator.viewport);
  exactLayout.state.anchorRect = fakeRect(100, 900, 240, 32);
};
const observationBeforeAcceptance = await reader.goToc({
  title: "第1章 中段",
  href: "EPUB/chapter01.xhtml#p003",
});
assert.equal(observationBeforeAcceptance.matched, false);
assert.equal(
  observationBeforeAcceptance.observation.lastObservation.code,
  "exact-anchor-not-visible",
);
assert.equal(exactLayout.state.animationFrames.size, 0);
reader.navigator.beforeGoAccepted = null;
exactLayout.state.anchorRect = fakeRect(100, 140, 240, 32);

exactLayout.state.current = false;
exactLayout.pool.currentFrames = [];
const animationFrameTargetPromise = reader.goToc({
  title: "第1章 中段",
  href: "EPUB/chapter01.xhtml#p003",
});
await new Promise((resolve) => setImmediate(resolve));
assert.equal(exactLayout.state.animationFrames.size, 1);
exactLayout.state.current = true;
exactLayout.pool.currentFrames = [exactLayout.frame];
assert.equal(exactLayout.runNextAnimationFrame(), true);
const animationFrameTarget = await animationFrameTargetPromise;
assert.equal(animationFrameTarget.matched, true);
assert.equal(
  animationFrameTarget.observation.source,
  "active-frame-anchor-visible",
);

exactLayout.iframe.style.visibility = "hidden";
const hiddenFrame = await reader.goToc({
  title: "第1章 中段",
  href: "EPUB/chapter01.xhtml#p003",
});
assert.equal(hiddenFrame.matched, false);
assert.equal(
  hiddenFrame.observation.lastObservation.code,
  "exact-frame-not-visible",
);
assert.equal(
  hiddenFrame.observation.lastObservation.evidence.hiddenBy,
  "visibility-hidden",
);
exactLayout.iframe.style.visibility = "";

exactLayout.iframe.ariaHidden = "true";
assert.equal(
  reader.evaluateTargetFrame({
    href: "EPUB/chapter01.xhtml",
    fragments: ["p003"],
  }).evidence.hiddenBy,
  "hidden-attribute",
);
exactLayout.iframe.ariaHidden = null;
exactLayout.iframe.style.opacity = "0";
assert.equal(
  reader.evaluateTargetFrame({
    href: "EPUB/chapter01.xhtml",
    fragments: ["p003"],
  }).evidence.hiddenBy,
  "opacity-zero",
);
exactLayout.iframe.style.opacity = "";

exactLayout.anchor.style.visibility = "hidden";
const hiddenAnchor = await reader.goToc({
  title: "第1章 中段",
  href: "EPUB/chapter01.xhtml#p003",
});
assert.equal(hiddenAnchor.matched, false);
assert.equal(
  hiddenAnchor.observation.lastObservation.code,
  "exact-anchor-not-visible",
);
assert.equal(
  hiddenAnchor.observation.lastObservation.evidence.hiddenBy,
  "visibility-hidden",
);
exactLayout.anchor.style.visibility = "";

exactLayout.anchor.ariaHidden = "true";
assert.equal(
  reader.evaluateTargetFrame({
    href: "EPUB/chapter01.xhtml",
    fragments: ["p003"],
  }).evidence.hiddenBy,
  "hidden-attribute",
);
exactLayout.anchor.ariaHidden = null;

exactLayout.state.frameClientRects = [
  fakeRect(-200, 0, 100, 400),
  fakeRect(700, 0, 100, 400),
];
exactLayout.state.frameRect = fakeRect(-200, 0, 1000, 400);
const separatedFrameRects = await reader.goToc({
  title: "第1章 中段",
  href: "EPUB/chapter01.xhtml#p003",
});
assert.equal(separatedFrameRects.matched, false);
assert.equal(
  separatedFrameRects.observation.lastObservation.code,
  "exact-frame-not-visible",
);

exactLayout.state.frameClientRects = [
  fakeRect(-200, 0, 100, 400),
  fakeRect(0, 0, 600, 400),
];
const visibleFrameFragment = await reader.goToc({
  title: "第1章 中段",
  href: "EPUB/chapter01.xhtml#p003",
});
assert.equal(visibleFrameFragment.matched, true);
exactLayout.state.frameClientRects = null;
exactLayout.state.frameRect = fakeRect(0, 0, 600, 400);

exactLayout.state.anchorClientRects = [
  fakeRect(-200, 140, 100, 32),
  fakeRect(700, 140, 100, 32),
];
exactLayout.state.anchorRect = fakeRect(-200, 140, 1000, 32);
const separatedAnchorRects = await reader.goToc({
  title: "第1章 中段",
  href: "EPUB/chapter01.xhtml#p003",
});
assert.equal(separatedAnchorRects.matched, false);
assert.equal(
  separatedAnchorRects.observation.lastObservation.code,
  "exact-anchor-not-visible",
);

exactLayout.state.anchorClientRects = [
  fakeRect(-200, 140, 100, 32),
  fakeRect(100, 140, 240, 32),
];
const visibleAnchorFragment = await reader.goToc({
  title: "第1章 中段",
  href: "EPUB/chapter01.xhtml#p003",
});
assert.equal(visibleAnchorFragment.matched, true);
exactLayout.state.anchorClientRects = null;
exactLayout.state.anchorRect = fakeRect(100, 140, 240, 32);

exactLayout.state.anchorRect = fakeRect(100, 900, 240, 32);
reader.navigator.visibleFragmentOverride = "p001";
const sameChapterWrongParagraph = await reader.goToc({
  title: "第1章 中段",
  href: "EPUB/chapter01.xhtml#p003",
});
assert.equal(sameChapterWrongParagraph.matched, false);
assert.equal(sameChapterWrongParagraph.requestAccepted, true);
assert.equal(sameChapterWrongParagraph.observation.status, "Unobservable");
assert.equal(sameChapterWrongParagraph.observation.lastObservation.status, "NotVisible");
assert.equal(
  sameChapterWrongParagraph.observation.lastObservation.reason,
  "The exact target anchor is not visible in the active reading viewport.",
);
reader.navigator.visibleFragmentOverride = null;

exactLayout.state.anchorPresent = false;
const missingExactAnchor = await reader.goToc({
  title: "第1章 中段",
  href: "EPUB/chapter01.xhtml#p003",
});
assert.equal(missingExactAnchor.matched, false);
assert.equal(missingExactAnchor.requestAccepted, true);
assert.equal(missingExactAnchor.observation.status, "Unobservable");
assert.equal(
  missingExactAnchor.observation.lastObservation.reason,
  "The exact target anchor is unavailable in the active EPUB frame.",
);

exactLayout.state.anchorPresent = true;
exactLayout.state.current = false;
exactLayout.pool.currentFrames = [];
const nonCurrentExactFrame = await reader.goToc({
  title: "第1章 中段",
  href: "EPUB/chapter01.xhtml#p003",
});
assert.equal(nonCurrentExactFrame.matched, false);
assert.equal(
  nonCurrentExactFrame.observation.lastObservation.reason,
  "The exact EPUB frame is loaded but is not the active frame.",
);

exactLayout.state.current = true;
exactLayout.pool.currentFrames = [exactLayout.frame];
exactLayout.state.attached = false;
exactLayout.iframe.parentElement = null;
const detachedExactFrame = await reader.goToc({
  title: "第1章 中段",
  href: "EPUB/chapter01.xhtml#p003",
});
assert.equal(detachedExactFrame.matched, false);
assert.equal(
  detachedExactFrame.observation.lastObservation.reason,
  "The exact EPUB frame is not attached to the reading surface.",
);

exactLayout.state.attached = true;
exactLayout.iframe.parentElement = exactLayout.surface;
exactLayout.state.frameRect = fakeRect(900, 0, 600, 400);
const offscreenExactFrame = await reader.goToc({
  title: "第1章 中段",
  href: "EPUB/chapter01.xhtml#p003",
});
assert.equal(offscreenExactFrame.matched, false);
assert.equal(
  offscreenExactFrame.observation.lastObservation.reason,
  "The exact EPUB frame is not visible in the reading viewport.",
);

exactLayout.state.frameRect = fakeRect(0, 0, 600, 400);
exactLayout.state.anchorRect = fakeRect(100, 140, 240, 32);
reader.navigator.emitObservations = false;

reader.navigator.rejectNextGo = true;
reader.navigator.emitObservationBeforeReject = true;
const earlyTocConfirmationWithReject = await reader.goToc({
  title: "第1章 中段",
  href: "EPUB/chapter01.xhtml#p003",
});
assert.equal(earlyTocConfirmationWithReject.requestAccepted, false);
assert.equal(
  earlyTocConfirmationWithReject.observation.status,
  "Rejected",
);
assert.equal(earlyTocConfirmationWithReject.matched, false);

const restoredTarget = await reader.goToc({
  title: "第1章 中段",
  href: "EPUB/chapter01.xhtml#p003",
});
assert.equal(restoredTarget.matched, true);

reader.navigator.emitObservations = false;
const savedNamedBookmark = {
  format: "epub",
  readium: positions[2].value,
};
const bookmarkRestore = await reader.goWithEvidence(savedNamedBookmark);
assert.equal(bookmarkRestore.requestAccepted, true);
assert.equal(bookmarkRestore.matched, true);
assert.equal(
  bookmarkRestore.observation.source,
  "active-frame-anchor-visible",
);
assert.equal(
  JSON.stringify(bookmarkRestore.actual.readium.locations.fragments),
  JSON.stringify(["p001"]),
);
assert.equal(
  JSON.stringify(
    bookmarkRestore.observation.evidence.requestedFragments,
  ),
  JSON.stringify(["p003"]),
);
reader.navigator.deferredGoCallbacks = [];
const supersededTargetPromise = reader.goToc({
  title: "第1章 中段",
  href: "EPUB/chapter01.xhtml#p003",
});
const currentTargetPromise = reader.goToc({
  title: "第1章 中段",
  href: "EPUB/chapter01.xhtml#p003",
});
assert.equal(reader.navigator.deferredGoCallbacks.length, 2);
reader.navigator.deferredGoCallbacks[1].callback(true);
const currentTarget = await currentTargetPromise;
assert.equal(currentTarget.matched, true);
reader.navigator.deferredGoCallbacks[0].callback(true);
const supersededTarget = await supersededTargetPromise;
assert.equal(supersededTarget.matched, false);
assert.equal(supersededTarget.observation.status, "Cancelled");
assert.equal(reader.pendingTargetObservation, null);
reader.navigator.deferredGoCallbacks = null;
reader.navigator.emitObservations = true;
reader.navigator.emitObservations = true;

reader.navigator.currentLocator = new FakeLocator({
  ...positions[0].value,
  locations: {...positions[0].locations, progression: 0.003},
});
const beforePreference = reader.locator();
reader.navigator.preferenceObservationTarget = reader.navigator.currentLocator;
reader.navigator.emitPreferenceObservation = true;
const preference = await reader.setReadingPreferences({
  fontSize: 1.5,
  scroll: true,
  colorScheme: "paper",
});
assert.equal(
  JSON.stringify(preference.requested),
  JSON.stringify({
    fontSize: 1.5,
    scroll: true,
    colorScheme: "paper",
    backgroundColor: "#F4ECD8",
    textColor: "#2B241B",
  }),
);
assert.equal(
  JSON.stringify(preference.before),
  JSON.stringify(beforePreference),
);
assert.equal(preference.positionPreserved, true);
assert.equal(preference.observation.status, "ConfirmedVisible");
assert.equal(preference.observation.observedAtUtc.length > 0, true);
assert.notEqual(
  preference.after.readium.locations.progression,
  preference.before.readium.locations.progression,
);
assert.equal(
  JSON.stringify(reader.navigator.preferenceCalls),
  JSON.stringify([{
    fontSize: 1.5,
    scroll: true,
    backgroundColor: "#F4ECD8",
    textColor: "#2B241B",
  }]),
);

reader.navigator.preferenceObservationTarget = reader.navigator.currentLocator;
reader.navigator.emitPreferenceObservation = true;
const alternatePreference = await reader.setReadingPreferences({
  fontSize: 1.25,
  scroll: false,
  colorScheme: "dark",
});
assert.equal(alternatePreference.requested.fontSize, 1.25);
assert.equal(alternatePreference.requested.scroll, false);
assert.equal(alternatePreference.requested.colorScheme, "dark");
assert.equal(reader.navigator.preferenceCalls[1].backgroundColor, "#171A1B");
assert.equal(reader.navigator.preferenceCalls[1].textColor, "#F2F4F5");
assert.equal("invertFilter" in reader.navigator.preferenceCalls[1], false);
assert.equal("darkenFilter" in reader.navigator.preferenceCalls[1], false);

reader.navigator.preferenceObservationTarget = reader.navigator.currentLocator;
reader.navigator.rejectNextGo = true;
const rejectedAfterEarlyConfirmation = await reader.setReadingPreferences({
  fontSize: 1.25,
  scroll: false,
});
assert.equal(rejectedAfterEarlyConfirmation.requestAccepted, false);
assert.equal(
  rejectedAfterEarlyConfirmation.observation.status,
  "ConfirmedVisible",
);
assert.equal(rejectedAfterEarlyConfirmation.positionPreserved, false);

console.log(
  JSON.stringify({
    status: "Passed",
    tocEntries: flat.length,
    nestedDepth: Math.max(...flattenToc(toc).map((item) => item.depth)),
    anchorNavigation: true,
    shortChapterExactAnchorWithoutViewportEvent: true,
    legacyLocatorOnlyShapeRejected: true,
    observationBeforeAcceptanceCannotComplete: true,
    boundedAnimationFrameRetry: true,
    hiddenFrameRejected: true,
    hiddenAnchorRejected: true,
    ariaHiddenAndOpacityRejected: true,
    separatedFrameRectsRejected: true,
    visibleFrameFragmentAccepted: true,
    separatedAnchorRectsRejected: true,
    visibleAnchorFragmentAccepted: true,
    missingExactAnchorUnobservable: true,
    nonCurrentFrameRejected: true,
    detachedFrameRejected: true,
    offscreenFrameRejected: true,
    offscreenAnchorRejected: true,
    rejectedRequestIsRejected: true,
    staleTargetCallbackCannotWin: true,
    namedBookmarkRestoreUsesVisibleAnchorEvidence: true,
    preferencePositionPreserved: true,
    colorSchemeUsesBackgroundAndTextColor: true,
    alternatePreferenceMergesFontAndColor: true,
    imageFiltersNotRequested: true,
    earlyConfirmationWithLateRejectIsNotSuccess: true,
    preferenceProgressionTolerance: true,
  }),
);
