(() => {
  "use strict";

  const state = {
    report: null,
    simulation: null,
    activeTab: "recommended",
    selectedIds: new Set(),
    autoIncludeCascade: true,
    expandedSymLinks: new Set(),
    searchQuery: "",
    scanSeq: 0,
    isLoading: false
  };

  const els = {};

  document.addEventListener("DOMContentLoaded", () => {
    cacheElements();
    initTheme();
    bindEvents();
    bootstrap();
  });

  function cacheElements() {
    els.rootPathInput = document.getElementById("rootPathInput");
    els.logAgeInput = document.getElementById("logAgeInput");
    els.skipLocalDbToggle = document.getElementById("skipLocalDbToggle");
    els.rescanBtn = document.getElementById("rescanBtn");
    els.openRootBtn = document.getElementById("openRootBtn");
    els.vsWarningPill = document.getElementById("vsWarningPill");
    els.themeToggleBtn = document.getElementById("themeToggleBtn");
    els.alertBanner = document.getElementById("alertBanner");

    els.kpiTotalSize = document.getElementById("kpiTotalSize");
    els.kpiTotalDetail = document.getElementById("kpiTotalDetail");
    els.kpiRecommendedSize = document.getElementById("kpiRecommendedSize");
    els.kpiRecommendedDetail = document.getElementById("kpiRecommendedDetail");
    els.kpiSelectedSize = document.getElementById("kpiSelectedSize");
    els.kpiSelectedBar = document.getElementById("kpiSelectedBar");
    els.kpiSelectedDetail = document.getElementById("kpiSelectedDetail");
    els.kpiRemainingSize = document.getElementById("kpiRemainingSize");
    els.kpiRemainingDetail = document.getElementById("kpiRemainingDetail");

    els.scanMetaLabel = document.getElementById("scanMetaLabel");
    els.stackedBar = document.getElementById("stackedBar");
    els.categoryLegend = document.getElementById("categoryLegend");
    els.donutChart = document.getElementById("donutChart");
    els.donutCenterValue = document.getElementById("donutCenterValue");

    els.cascadeBanner = document.getElementById("cascadeBanner");
    els.cascadeSummaryText = document.getElementById("cascadeSummaryText");
    els.cascadeChips = document.getElementById("cascadeChips");
    els.cascadeToggleBanner = document.getElementById("cascadeToggleBanner");
    els.cascadeToggleFooter = document.getElementById("cascadeToggleFooter");

    els.tabBadges = {
      recommended: document.getElementById("tabBadgeRecommended"),
      appversions: document.getElementById("tabBadgeAppVersions"),
      configs: document.getElementById("tabBadgeConfigs"),
      symlinks: document.getElementById("tabBadgeSymLinks"),
      logs: document.getElementById("tabBadgeLogs"),
      localdb: document.getElementById("tabBadgeLocalDb")
    };

    els.selectRecommendedBtn = document.getElementById("selectRecommendedBtn");
    els.selectSupersededBtn = document.getElementById("selectSupersededBtn");
    els.clearSelectionBtn = document.getElementById("clearSelectionBtn");
    els.searchInput = document.getElementById("searchInput");
    els.tabContent = document.getElementById("tabContent");

    els.footerSummaryText = document.getElementById("footerSummaryText");
    els.dryRunBtn = document.getElementById("dryRunBtn");
    els.exportScriptBtn = document.getElementById("exportScriptBtn");
    els.cleanSelectedBtn = document.getElementById("cleanSelectedBtn");

    els.modalOverlay = document.getElementById("modalOverlay");
    els.modalTitle = document.getElementById("modalTitle");
    els.modalBody = document.getElementById("modalBody");
    els.modalFooter = document.getElementById("modalFooter");
    els.modalCloseBtn = document.getElementById("modalCloseBtn");
  }

  function initTheme() {
    const saved = localStorage.getItem("citrus_ude_theme") || "dark";
    document.documentElement.setAttribute("data-theme", saved);
    updateThemeBtnLabel(saved);
  }

  function updateThemeBtnLabel(theme) {
    els.themeToggleBtn.textContent = theme === "dark" ? "Light Mode" : "Dark Mode";
  }

  function bindEvents() {
    els.themeToggleBtn.addEventListener("click", () => {
      const current = document.documentElement.getAttribute("data-theme") || "dark";
      const next = current === "dark" ? "light" : "dark";
      document.documentElement.setAttribute("data-theme", next);
      localStorage.setItem("citrus_ude_theme", next);
      updateThemeBtnLabel(next);
    });

    els.rescanBtn.addEventListener("click", () => loadAnalysis());
    els.rootPathInput.addEventListener("keydown", (e) => {
      if (e.key === "Enter") loadAnalysis();
    });
    els.logAgeInput.addEventListener("change", () => loadAnalysis());
    els.skipLocalDbToggle.addEventListener("change", () => loadAnalysis());

    els.openRootBtn.addEventListener("click", () => {
      if (state.report) openFolder(state.report.rootPath);
    });

    document.querySelectorAll(".tab-btn").forEach((btn) => {
      btn.addEventListener("click", () => {
        document.querySelectorAll(".tab-btn").forEach((b) => b.classList.remove("active"));
        btn.classList.add("active");
        state.activeTab = btn.dataset.tab;
        renderActiveTab();
      });
    });

    els.selectRecommendedBtn.addEventListener("click", () => {
      if (!state.report) return;
      state.selectedIds.clear();
      for (const c of state.report.candidates) {
        if (c.isRecommended && !c.isProtected) {
          state.selectedIds.add(c.id);
        }
      }
      recomputeAndRender();
    });

    els.selectSupersededBtn.addEventListener("click", () => {
      if (!state.report) return;
      for (const c of state.report.candidates) {
        if ((c.isRecommended || c.status === "Superseded") && !c.isProtected) {
          state.selectedIds.add(c.id);
        }
      }
      recomputeAndRender();
    });

    els.clearSelectionBtn.addEventListener("click", () => {
      state.selectedIds.clear();
      recomputeAndRender();
    });

    els.searchInput.addEventListener("input", () => {
      state.searchQuery = els.searchInput.value.trim().toLowerCase();
      renderActiveTab();
    });

    const onCascadeChange = (checked) => {
      state.autoIncludeCascade = checked;
      els.cascadeToggleBanner.checked = checked;
      els.cascadeToggleFooter.checked = checked;
      recomputeAndRender();
    };
    els.cascadeToggleBanner.addEventListener("change", (e) => onCascadeChange(e.target.checked));
    els.cascadeToggleFooter.addEventListener("change", (e) => onCascadeChange(e.target.checked));

    // Delegated interactions inside tabContent
    els.tabContent.addEventListener("change", (e) => {
      const cb = e.target.closest("input[data-candidate-id]");
      if (!cb) return;
      const id = cb.dataset.candidateId;
      if (cb.checked) state.selectedIds.add(id);
      else state.selectedIds.delete(id);
      recomputeAndRender();
    });

    els.tabContent.addEventListener("click", (e) => {
      const openBtn = e.target.closest("button[data-open-path]");
      if (openBtn) {
        openFolder(openBtn.dataset.openPath);
        return;
      }

      const expandBtn = e.target.closest("button[data-expand-sym]");
      if (expandBtn) {
        const symId = expandBtn.dataset.expandSym;
        if (state.expandedSymLinks.has(symId)) state.expandedSymLinks.delete(symId);
        else state.expandedSymLinks.add(symId);
        renderActiveTab();
        return;
      }

      const oldLogsBtn = e.target.closest("#selectOldLogsBtn");
      if (oldLogsBtn && state.report) {
        for (const l of state.report.logs) {
          if (l.status === "OldLog") state.selectedIds.add(l.id);
        }
        recomputeAndRender();
      }
    });

    els.dryRunBtn.addEventListener("click", () => showDryRunModal());
    els.exportScriptBtn.addEventListener("click", () => downloadPsScript());
    els.cleanSelectedBtn.addEventListener("click", () => showConfirmCleanModal());

    els.modalCloseBtn.addEventListener("click", closeModal);
    els.modalOverlay.addEventListener("click", (e) => {
      if (e.target === els.modalOverlay) closeModal();
    });
  }

  async function bootstrap() {
    try {
      const res = await fetch("/api/health");
      if (res.ok) {
        const health = await res.json();
        els.rootPathInput.value = health.defaultPath || "";
        els.logAgeInput.value = String(health.defaultLogAgeDays ?? 14);
        els.skipLocalDbToggle.checked = Boolean(health.defaultSkipLocalDb);
      }
    } catch {
      // Ignore health bootstrap failures and proceed with default scan
    }
    await loadAnalysis();
  }

  async function loadAnalysis() {
    const seq = ++state.scanSeq;
    state.isLoading = true;
    els.rescanBtn.disabled = true;
    els.rescanBtn.textContent = "Scanning 1%...";
    hideAlert();
    renderScanProgress({
      percent: 1,
      stage: "Starting scan...",
      detail: "Initializing Dynamics 365 UDE storage analyzer...",
      filesScanned: 0,
      bytesScannedFormatted: "0 B",
      elapsedMs: 0
    });

    try {
      const startRes = await fetch("/api/scan/start", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          path: els.rootPathInput.value.trim() || null,
          logAgeDays: parseInt(els.logAgeInput.value || "14", 10),
          skipLocalDb: els.skipLocalDbToggle.checked
        })
      });
      const startData = await startRes.json();
      if (!startRes.ok) {
        throw new Error(startData.error || `HTTP ${startRes.status}`);
      }

      const jobId = startData.jobId;
      let job = null;

      while (seq === state.scanSeq) {
        const pollRes = await fetch(`/api/scan/${encodeURIComponent(jobId)}`);
        const pollData = await pollRes.json();
        if (!pollRes.ok) {
          throw new Error(pollData.error || `HTTP ${pollRes.status}`);
        }
        if (seq !== state.scanSeq) return;

        job = pollData;
        if (job.progress) {
          els.rescanBtn.textContent = `Scanning ${job.progress.percent}%...`;
          renderScanProgress(job.progress);
        }

        if (job.status === "Completed") {
          break;
        }
        if (job.status === "Failed") {
          throw new Error(job.error || "Scan failed.");
        }

        await new Promise((resolve) => setTimeout(resolve, 250));
      }

      if (seq !== state.scanSeq || !job || !job.report) return;

      const data = job.report;
      state.report = data;
      els.rootPathInput.value = data.rootPath;

      // Keep only selections that still exist after rescan
      const validIds = new Set(data.candidates.map((c) => c.id));
      for (const existing of Array.from(state.selectedIds)) {
        if (!validIds.has(existing)) state.selectedIds.delete(existing);
      }

      renderOverview();
      recomputeAndRender();
    } catch (err) {
      if (seq !== state.scanSeq) return;
      showAlert(`Scan error: ${err.message}`, true);
      els.tabContent.innerHTML = `<div class="empty-state">${escapeHtml(err.message)}</div>`;
    } finally {
      if (seq === state.scanSeq) {
        state.isLoading = false;
        els.rescanBtn.disabled = false;
        els.rescanBtn.textContent = "Rescan";
      }
    }
  }

  function renderScanProgress(p) {
    const pct = Math.max(0, Math.min(100, p.percent || 0));
    const elapsedSec = ((p.elapsedMs || 0) / 1000).toFixed(1);
    const filesText = (p.filesScanned || 0).toLocaleString();
    const bytesText = p.bytesScannedFormatted || "0 B";

    els.tabContent.innerHTML = `
      <div class="scan-progress-card">
        <div class="scan-progress-top">
          <div>
            <div class="scan-progress-stage">${escapeHtml(p.stage || "Scanning...")}</div>
            <div class="scan-progress-detail mono">${escapeHtml(p.detail || "")}</div>
          </div>
          <div class="scan-progress-pct num">${pct}%</div>
        </div>
        <div class="scan-progress-track" role="progressbar" aria-valuenow="${pct}" aria-valuemin="0" aria-valuemax="100">
          <div class="scan-progress-fill" style="width:${pct}%"></div>
        </div>
        <div class="scan-progress-stats num">
          <span><strong>${filesText}</strong> files scanned</span>
          <span><strong>${escapeHtml(bytesText)}</strong> measured</span>
          <span><strong>${elapsedSec}s</strong> elapsed</span>
        </div>
      </div>
    `;
  }

  function recomputeAndRender() {
    if (!state.report) return;
    state.simulation = computeSimulationLocally();
    renderSelectionState();
    renderActiveTab();
  }

  function computeSimulationLocally() {
    const r = state.report;
    const candidateById = new Map();
    for (const c of r.candidates) {
      candidateById.set(c.id.toLowerCase(), c);
    }

    const requested = new Set();
    for (const id of state.selectedIds) {
      const cand = candidateById.get(String(id).toLowerCase());
      if (cand) requested.add(cand.id);
    }

    const effective = new Set(requested);
    const newlyOrphanedAppVersions = [];
    const newlyOrphanedSymLinks = [];
    const warnings = [];

    for (const app of r.appVersions) {
      if (requested.has(app.id) || !app.referencedByConfigIds || app.referencedByConfigIds.length === 0) {
        continue;
      }
      if (app.referencedByConfigIds.every((cfgId) => requested.has(cfgId))) {
        newlyOrphanedAppVersions.push({
          id: app.id,
          category: "AppVersion",
          name: app.version,
          path: app.path,
          sizeBytes: app.totalSizeBytes,
          sizeFormatted: app.totalSizeFormatted
        });
        if (state.autoIncludeCascade) {
          effective.add(app.id);
        }
      }
    }

    for (const sym of r.symLinks) {
      if (requested.has(sym.id) || !sym.referencedByConfigIds || sym.referencedByConfigIds.length === 0) {
        continue;
      }
      if (sym.referencedByConfigIds.every((cfgId) => requested.has(cfgId))) {
        newlyOrphanedSymLinks.push({
          id: sym.id,
          category: "SymLink",
          name: sym.name,
          path: sym.path,
          sizeBytes: sym.realSizeBytes,
          sizeFormatted: sym.realSizeFormatted
        });
        if (state.autoIncludeCascade) {
          effective.add(sym.id);
        }
      }
    }

    if (r.visualStudioRunning) {
      warnings.push(`Visual Studio is currently running (${(r.runningVsProcesses || []).join(", ")}). Close Visual Studio before deleting active/LocalDB files.`);
    }

    for (const id of effective) {
      const cand = candidateById.get(id.toLowerCase());
      if (cand && cand.isProtected) {
        warnings.push(`Protected item selected (${cand.name}): ${cand.protectionReason || "Protected from accidental deletion."}`);
      }
    }

    for (const app of r.appVersions) {
      if (!effective.has(app.id) || !app.referencedByConfigIds || app.referencedByConfigIds.length === 0) {
        continue;
      }
      const remainingRefs = app.referencedByConfigIds.filter((cfgId) => !effective.has(cfgId));
      if (remainingRefs.length > 0) {
        warnings.push(`App Version ${app.version} is still referenced by ${remainingRefs.length} unselected configuration(s): ${remainingRefs.join(", ")}.`);
      }
    }

    const sumWithoutDoubleCount = (idSet) => {
      let total = 0;
      for (const id of idSet) {
        const cand = candidateById.get(id.toLowerCase());
        if (!cand) continue;
        if (id.toLowerCase().startsWith("bak:")) {
          const ver = id.slice(4);
          if (idSet.has(`appver:${ver}`)) continue;
        }
        total += cand.sizeBytes;
      }
      return total;
    };

    const selectedBytes = sumWithoutDoubleCount(requested);
    const totalReclaimBytes = sumWithoutDoubleCount(effective);
    const cascadeAdditionalBytes = Math.max(0, totalReclaimBytes - selectedBytes);
    const remainingBytes = Math.max(0, r.summary.totalBytes - totalReclaimBytes);

    let localDbDetachCount = 0;
    let localDbDropCount = 0;
    let junctionUnlinkCount = 0;

    const cfgMap = new Map(r.configurations.map((c) => [c.id, c]));
    const symMap = new Map(r.symLinks.map((s) => [s.id, s]));

    for (const id of effective) {
      if (cfgMap.has(id)) {
        const cfg = cfgMap.get(id);
        localDbDetachCount += (cfg.attachedDatabases || []).filter((d) => !d.isGhost && !d.isRestoring).length;
      } else if (id.toLowerCase().startsWith("ghostdb:")) {
        localDbDropCount++;
      } else if (symMap.has(id)) {
        const sym = symMap.get(id);
        junctionUnlinkCount += (sym.junctions || []).length;
      }
    }

    return {
      requestedSelectedIds: Array.from(requested),
      effectiveSelectedIds: Array.from(effective),
      newlyOrphanedAppVersions,
      newlyOrphanedSymLinks,
      warnings,
      selectedBytes,
      selectedFormatted: formatBytes(selectedBytes),
      cascadeAdditionalBytes,
      cascadeAdditionalFormatted: formatBytes(cascadeAdditionalBytes),
      totalReclaimBytes,
      totalReclaimFormatted: formatBytes(totalReclaimBytes),
      remainingBytes,
      remainingFormatted: formatBytes(remainingBytes),
      localDbDetachCount,
      localDbDropCount,
      junctionUnlinkCount
    };
  }

  function renderOverview() {
    const r = state.report;
    const s = r.summary;

    els.vsWarningPill.classList.toggle("hidden", !r.visualStudioRunning);
    if (r.localDbWarning) {
      showAlert(r.localDbWarning, false);
    }

    els.kpiTotalSize.textContent = s.totalFormatted;
    els.kpiTotalDetail.textContent = `${s.appVersionsCount} versions • ${s.xppConfigCount} XPPConfig • ${s.symLinksCount} symlinks • ${s.logsCount} logs`;

    els.kpiRecommendedSize.textContent = s.recommendedFormatted;
    const recPct = s.totalBytes > 0 ? Math.round((s.recommendedBytes / s.totalBytes) * 100) : 0;
    els.kpiRecommendedDetail.textContent = `${s.recommendedCount} unreferenced/stale items (${recPct}% of total)`;

    els.scanMetaLabel.textContent = `Scanned in ${r.scanDurationMs} ms • ${r.localDbChecked ? `${s.totalAttachedLocalDbCount} LocalDB(s) inspected` : "LocalDB not checked"}`;

    renderBreakdownCharts(s);

    const recAndSupCount = r.candidates.filter((c) => c.isRecommended).length;
    els.tabBadges.recommended.textContent = String(recAndSupCount);
    els.tabBadges.appversions.textContent = String(r.appVersions.length);
    els.tabBadges.configs.textContent = String(r.configurations.length);
    els.tabBadges.symlinks.textContent = String(r.symLinks.length);
    els.tabBadges.logs.textContent = String(r.logs.length);
    els.tabBadges.localdb.textContent = String(r.allLocalDbs.length);
  }

  function renderBreakdownCharts(s) {
    const categories = [
      { label: "App Versions", bytes: s.appVersionsBytes, color: "#f59e0b" },
      { label: "XPPConfig / XRef DBs", bytes: s.xppConfigBytes, color: "#38bdf8" },
      { label: "Runtime SymLinks", bytes: s.symLinksBytes, color: "#a78bfa" },
      { label: "Logs", bytes: s.logsBytes, color: "#10b981" }
    ];

    const total = Math.max(1, s.totalBytes);
    els.stackedBar.innerHTML = categories
      .filter((c) => c.bytes > 0)
      .map((c) => {
        const pct = Math.max(1, (c.bytes / total) * 100);
        return `<div class="stacked-seg" style="width:${pct.toFixed(2)}%;background:${c.color}" title="${escapeHtml(c.label)}: ${formatBytes(c.bytes)}"></div>`;
      })
      .join("");

    els.categoryLegend.innerHTML = categories
      .map((c) => {
        const pct = s.totalBytes > 0 ? ((c.bytes / s.totalBytes) * 100).toFixed(1) : "0.0";
        return `<div class="legend-item">
          <span class="legend-dot" style="background:${c.color}"></span>
          <span>${escapeHtml(c.label)}: <strong class="num">${formatBytes(c.bytes)}</strong> <span class="muted">(${pct}%)</span></span>
        </div>`;
      })
      .join("");

    // Render SVG Donut
    els.donutCenterValue.textContent = s.totalFormatted;
    const radius = 44;
    const circumference = 2 * Math.PI * radius;
    let offset = 0;

    const rings = categories
      .filter((c) => c.bytes > 0)
      .map((c) => {
        const frac = c.bytes / total;
        const dash = frac * circumference;
        const svgCircle = `<circle cx="60" cy="60" r="${radius}" fill="none" stroke="${c.color}" stroke-width="14" stroke-dasharray="${dash.toFixed(2)} ${(circumference - dash).toFixed(2)}" stroke-dashoffset="${(-offset).toFixed(2)}" transform="rotate(-90 60 60)"/>`;
        offset += dash;
        return svgCircle;
      })
      .join("");

    els.donutChart.innerHTML = `<circle cx="60" cy="60" r="${radius}" fill="none" stroke="var(--border)" stroke-width="14"/>${rings}`;
  }

  function renderSelectionState() {
    const r = state.report;
    const sim = state.simulation;
    if (!r) return;

    const effCount = sim ? sim.effectiveSelectedIds.length : state.selectedIds.size;
    const totalReclaimBytes = sim ? sim.totalReclaimBytes : 0;
    const totalReclaimFmt = sim ? sim.totalReclaimFormatted : "0 B";
    const remainingFmt = sim ? sim.remainingFormatted : r.summary.totalFormatted;
    const cascadeCount = sim ? sim.newlyOrphanedAppVersions.length + sim.newlyOrphanedSymLinks.length : 0;

    const pct = r.summary.totalBytes > 0
      ? Math.min(100, Math.round((totalReclaimBytes / r.summary.totalBytes) * 100))
      : 0;

    els.kpiSelectedSize.textContent = totalReclaimFmt;
    els.kpiSelectedBar.style.width = `${pct}%`;
    els.kpiSelectedDetail.textContent = cascadeCount > 0 && state.autoIncludeCascade
      ? `${effCount} items (${sim.selectedFormatted} direct + ${sim.cascadeAdditionalFormatted} cascade)`
      : `${effCount} items selected (${pct}% of total)`;

    els.kpiRemainingSize.textContent = remainingFmt;
    els.kpiRemainingDetail.textContent = totalReclaimBytes > 0
      ? `Saves ${pct}% disk footprint`
      : "No items selected yet";

    // Cascade banner
    if (sim && cascadeCount > 0) {
      els.cascadeBanner.classList.remove("hidden");
      const verb = state.autoIncludeCascade ? "auto-included" : "available";
      els.cascadeSummaryText.textContent =
        `${sim.newlyOrphanedAppVersions.length} App Version(s) and ${sim.newlyOrphanedSymLinks.length} SymLink(s) become unreferenced (+${sim.cascadeAdditionalFormatted} ${verb})`;
      const chips = [...sim.newlyOrphanedAppVersions, ...sim.newlyOrphanedSymLinks]
        .map((item) => `<span class="cascade-chip"><strong>${escapeHtml(item.category)}:</strong> ${escapeHtml(item.name)} (${escapeHtml(item.sizeFormatted)})</span>`)
        .join("");
      els.cascadeChips.innerHTML = chips;
    } else {
      els.cascadeBanner.classList.add("hidden");
    }

    // Bottom Action Bar
    const cascadeNote = cascadeCount > 0 && state.autoIncludeCascade ? ` (incl. ${cascadeCount} cascaded)` : "";
    els.footerSummaryText.textContent = `${effCount} item(s) selected • ${totalReclaimFmt} to reclaim${cascadeNote}`;

    const hasEffective = effCount > 0;
    els.dryRunBtn.disabled = !hasEffective;
    els.exportScriptBtn.disabled = !hasEffective;
    els.cleanSelectedBtn.disabled = !hasEffective;
  }

  function renderActiveTab() {
    if (!state.report) return;
    switch (state.activeTab) {
      case "recommended": renderRecommendedTab(); break;
      case "appversions": renderAppVersionsTab(); break;
      case "configs": renderConfigsTab(); break;
      case "symlinks": renderSymLinksTab(); break;
      case "logs": renderLogsTab(); break;
      case "localdb": renderLocalDbTab(); break;
    }
  }

  function isEffectivelySelected(id) {
    if (state.selectedIds.has(id)) return true;
    return Boolean(state.autoIncludeCascade && state.simulation?.effectiveSelectedIds.includes(id));
  }

  function isCascadedOnly(id) {
    return !state.selectedIds.has(id) && Boolean(state.simulation?.effectiveSelectedIds.includes(id));
  }

  function matchesSearch(...fields) {
    if (!state.searchQuery) return true;
    return fields.some((f) => f && String(f).toLowerCase().includes(state.searchQuery));
  }

  function renderRecommendedTab() {
    const candidates = state.report.candidates.filter((c) =>
      (c.isRecommended || c.status === "Superseded" || c.status === "BrokenVersionRef")
      && matchesSearch(c.name, c.category, c.status, c.path, c.reason)
    );

    if (candidates.length === 0) {
      els.tabContent.innerHTML = `<div class="empty-state">No unreferenced, superseded, or stale cleanup candidates match your filter.</div>`;
      return;
    }

    const groups = [
      {
        title: "Safe Unreferenced & Orphaned Items (Recommended)",
        subtitle: "Not referenced by any XPPConfig .json file, or older logs / ghost LocalDB entries.",
        items: candidates.filter((c) => c.isRecommended)
      },
      {
        title: "Superseded & Broken Environment Configurations (Optional)",
        subtitle: "Older environment configs replaced by newer versions (selecting them may cascade-unlock App Versions & SymLinks!).",
        items: candidates.filter((c) => !c.isRecommended)
      }
    ].filter((g) => g.items.length > 0);

    els.tabContent.innerHTML = groups.map((g) => `
      <div class="section-card">
        <div class="section-card-header">
          <div>
            <h3>${escapeHtml(g.title)}</h3>
            <div class="subdetail">${escapeHtml(g.subtitle)}</div>
          </div>
          <span class="badge badge-citrus num">${formatBytes(g.items.reduce((a, b) => a + b.sizeBytes, 0))}</span>
        </div>
        <table class="data-table">
          <thead>
            <tr>
              <th style="width:40px">Pick</th>
              <th>Item &amp; Category</th>
              <th>Status</th>
              <th>Size</th>
              <th>Why It Can Be Cleaned</th>
              <th style="width:100px">Action</th>
            </tr>
          </thead>
          <tbody>
            ${g.items.map((c) => renderCandidateRow(c)).join("")}
          </tbody>
        </table>
      </div>
    `).join("");
  }

  function renderCandidateRow(c) {
    const checked = isEffectivelySelected(c.id);
    const cascaded = isCascadedOnly(c.id);
    return `
      <tr class="${cascaded ? "row-cascaded" : ""} ${c.isProtected ? "row-protected" : ""}">
        <td>
          <input type="checkbox" data-candidate-id="${escapeHtml(c.id)}" ${checked ? "checked" : ""} ${c.isProtected ? "disabled title=\"Protected\"" : ""}>
        </td>
        <td>
          <div><strong>${escapeHtml(c.name)}</strong> <span class="chip">${escapeHtml(c.category)}</span></div>
          <div class="subdetail mono">${escapeHtml(c.path)}</div>
        </td>
        <td>
          ${renderStatusBadge(c.status)}
          ${cascaded ? '<span class="badge badge-citrus">Cascaded</span>' : ""}
        </td>
        <td class="num"><strong>${escapeHtml(c.sizeFormatted)}</strong></td>
        <td>${escapeHtml(c.reason)}</td>
        <td>
          ${c.path && c.category !== "GhostDatabase" ? `<button class="btn btn-ghost btn-sm" type="button" data-open-path="${escapeHtml(c.path)}">Open</button>` : ""}
        </td>
      </tr>
    `;
  }

  function renderAppVersionsTab() {
    const items = state.report.appVersions.filter((v) =>
      matchesSearch(v.version, v.status, v.path, v.reason, v.referencedByEnvNames.join(" "))
    );

    if (items.length === 0) {
      els.tabContent.innerHTML = `<div class="empty-state">No Dynamics 365 application version folders found.</div>`;
      return;
    }

    const cascadedAppIds = new Set((state.simulation?.newlyOrphanedAppVersions || []).map((x) => x.id));

    els.tabContent.innerHTML = `
      <div class="section-card">
        <div class="section-card-header">
          <div>
            <h3>Application Versions (${items.length})</h3>
            <div class="subdetail">Shared across UDE environments. Deleting a version only becomes safe when 0 active configs reference it.</div>
          </div>
        </div>
        <table class="data-table">
          <thead>
            <tr>
              <th style="width:40px">Pick</th>
              <th>Version</th>
              <th>Status</th>
              <th>Size Breakdown</th>
              <th>Referenced By</th>
              <th>Details &amp; Optional .bak</th>
              <th style="width:90px">Action</th>
            </tr>
          </thead>
          <tbody>
            ${items.map((v) => {
              const checked = isEffectivelySelected(v.id);
              const cascaded = cascadedAppIds.has(v.id);
              const envChips = v.referencedByEnvNames.length > 0
                ? v.referencedByEnvNames.map((e) => `<span class="chip">${escapeHtml(e)}</span>`).join("")
                : `<span class="muted">No .json configs</span>`;
              const bakBox = v.xrefBackupCandidate && v.status !== "Orphaned"
                ? `<div class="subdetail" style="margin-top:6px">
                    <label style="display:inline-flex;align-items:center;gap:6px;cursor:pointer">
                      <input type="checkbox" data-candidate-id="${escapeHtml(v.xrefBackupCandidate.id)}" ${isEffectivelySelected(v.xrefBackupCandidate.id) ? "checked" : ""}>
                      <span>Delete only <code>DYNAMICSXREFDB.bak</code> (<strong>${escapeHtml(v.xrefBackupCandidate.sizeFormatted)}</strong>)</span>
                    </label>
                  </div>`
                : "";
              return `
                <tr class="${cascaded ? "row-cascaded" : ""}">
                  <td><input type="checkbox" data-candidate-id="${escapeHtml(v.id)}" ${checked ? "checked" : ""}></td>
                  <td>
                    <strong class="mono">${escapeHtml(v.version)}</strong>
                    <div class="subdetail mono">${escapeHtml(v.path)}</div>
                  </td>
                  <td>
                    ${renderStatusBadge(v.status)}
                    ${cascaded ? '<span class="badge badge-citrus">Cascade Orphan!</span>' : ""}
                  </td>
                  <td class="num">
                    <strong>${escapeHtml(v.totalSizeFormatted)}</strong>
                    <div class="subdetail">Packages: ${formatBytes(v.packagesSizeBytes)}${v.xrefBackupSizeBytes > 0 ? ` • .bak: ${formatBytes(v.xrefBackupSizeBytes)}` : ""}</div>
                  </td>
                  <td>${envChips}</td>
                  <td>
                    <div>${escapeHtml(v.reason)}</div>
                    ${bakBox}
                  </td>
                  <td><button class="btn btn-ghost btn-sm" type="button" data-open-path="${escapeHtml(v.path)}">Open</button></td>
                </tr>
              `;
            }).join("")}
          </tbody>
        </table>
      </div>
    `;
  }

  function renderConfigsTab() {
    const items = state.report.configurations.filter((c) =>
      matchesSearch(c.key, c.environmentName, c.appVersion, c.status, c.reason, c.modelStoreFolder)
    );

    if (items.length === 0) {
      els.tabContent.innerHTML = `<div class="empty-state">No XPPConfig environments or XRef database folders found.</div>`;
      return;
    }

    // Group by environmentName
    const grouped = new Map();
    for (const c of items) {
      const env = c.environmentName || "(Unknown)";
      if (!grouped.has(env)) grouped.set(env, []);
      grouped.get(env).push(c);
    }

    els.tabContent.innerHTML = Array.from(grouped.entries()).map(([envName, cfgs]) => `
      <div class="section-card">
        <div class="section-card-header">
          <div>
            <h3>Environment: <span class="mono">${escapeHtml(envName)}</span></h3>
            <div class="subdetail">${cfgs.length} configuration / XRef entry(ies)</div>
          </div>
          <span class="badge badge-sky num">${formatBytes(cfgs.reduce((a, b) => a + b.totalSizeBytes, 0))}</span>
        </div>
        <table class="data-table">
          <thead>
            <tr>
              <th style="width:40px">Pick</th>
              <th>Config / Version</th>
              <th>Status</th>
              <th>Size</th>
              <th>LocalDB &amp; Source Repo</th>
              <th style="width:90px">Action</th>
            </tr>
          </thead>
          <tbody>
            ${cfgs.map((c) => {
              const checked = isEffectivelySelected(c.id);
              const dbsHtml = c.attachedDatabases.length > 0
                ? c.attachedDatabases.map((d) =>
                    `<span class="chip mono">${escapeHtml(d.databaseName)} [${escapeHtml(d.stateDesc)}]</span>`
                  ).join("")
                : `<span class="muted">No attached LocalDB</span>`;
              const sourceHtml = c.modelStoreFolder
                ? `<div class="subdetail">ModelStore: <span class="mono">${escapeHtml(c.modelStoreFolder)}</span> <span class="badge badge-emerald">Source repo — never touched</span></div>`
                : "";
              const targetOpen = c.xrefFolderPath || c.jsonPath || "";
              return `
                <tr class="${c.isProtected ? "row-protected" : ""}">
                  <td>
                    <input type="checkbox" data-candidate-id="${escapeHtml(c.id)}" ${checked ? "checked" : ""} ${c.isProtected ? "disabled title=\"Protected while restoring/template\"" : ""}>
                  </td>
                  <td>
                    <strong class="mono">${escapeHtml(c.key)}</strong>
                    <div class="subdetail">App Version: <span class="mono">${escapeHtml(c.appVersion || "Unknown")}</span> • ${c.hasJson ? ".json present" : "No .json"} • ${c.hasXrefFolder ? "XRef folder present" : "No XRef folder"}</div>
                  </td>
                  <td>${renderStatusBadge(c.status)}</td>
                  <td class="num"><strong>${escapeHtml(c.totalSizeFormatted)}</strong></td>
                  <td>
                    <div>${dbsHtml}</div>
                    <div class="subdetail">${escapeHtml(c.reason)}</div>
                    ${sourceHtml}
                  </td>
                  <td>
                    ${targetOpen ? `<button class="btn btn-ghost btn-sm" type="button" data-open-path="${escapeHtml(targetOpen)}">Open</button>` : ""}
                  </td>
                </tr>
              `;
            }).join("")}
          </tbody>
        </table>
      </div>
    `).join("");
  }

  function renderSymLinksTab() {
    const items = state.report.symLinks.filter((s) =>
      matchesSearch(s.name, s.status, s.path, s.reason, s.referencedByEnvNames.join(" "))
    );

    if (items.length === 0) {
      els.tabContent.innerHTML = `<div class="empty-state">No RuntimeSymLinks folders found.</div>`;
      return;
    }

    const cascadedSymIds = new Set((state.simulation?.newlyOrphanedSymLinks || []).map((x) => x.id));

    els.tabContent.innerHTML = `
      <div class="section-card">
        <div class="section-card-header">
          <div>
            <h3>RuntimeSymLinks (${items.length})</h3>
            <div class="subdetail">NTFS junctions are unlinked safely before folder deletion — target source code repositories and AppVersions are never traversed or deleted via junctions.</div>
          </div>
        </div>
        <table class="data-table">
          <thead>
            <tr>
              <th style="width:40px">Pick</th>
              <th>Folder Name</th>
              <th>Status</th>
              <th>Real Size</th>
              <th>Junctions &amp; Safety</th>
              <th style="width:90px">Action</th>
            </tr>
          </thead>
          <tbody>
            ${items.map((s) => {
              const checked = isEffectivelySelected(s.id);
              const cascaded = cascadedSymIds.has(s.id);
              const expanded = state.expandedSymLinks.has(s.id);
              const hasSourceLink = s.junctions.some((j) => j.isSourceCodeLink);
              const junctionsHtml = expanded && s.junctions.length > 0
                ? `<div class="junction-list">${s.junctions.map((j) => `
                    <div class="junction-row">
                      <strong class="mono">${escapeHtml(j.name)}</strong>
                      <span>&rarr;</span>
                      <span class="mono">${escapeHtml(j.target || "(unresolved)")}</span>
                      ${j.targetExists ? '<span class="badge badge-emerald">Target Exists</span>' : '<span class="badge badge-danger">Missing Target</span>'}
                      ${j.isSourceCodeLink ? '<span class="badge badge-sky">Junction-Safe (Source Repo)</span>' : ""}
                    </div>
                  `).join("")}</div>`
                : "";
              return `
                <tr class="${cascaded ? "row-cascaded" : ""}">
                  <td><input type="checkbox" data-candidate-id="${escapeHtml(s.id)}" ${checked ? "checked" : ""}></td>
                  <td>
                    <strong class="mono">${escapeHtml(s.name)}</strong>
                    <div class="subdetail mono">${escapeHtml(s.path)}</div>
                  </td>
                  <td>
                    ${renderStatusBadge(s.status)}
                    ${cascaded ? '<span class="badge badge-citrus">Cascade Orphan!</span>' : ""}
                  </td>
                  <td class="num">
                    <strong>${escapeHtml(s.realSizeFormatted)}</strong>
                    <div class="subdetail">${s.realFileCount} real file(s)</div>
                  </td>
                  <td>
                    <div>
                      <span class="chip">${s.junctions.length} junction(s)</span>
                      ${hasSourceLink ? '<span class="badge badge-sky">Junction-Safe Shield</span>' : ""}
                      ${s.junctions.length > 0 ? `<button class="btn btn-ghost btn-sm" type="button" data-expand-sym="${escapeHtml(s.id)}">${expanded ? "Hide Targets" : "Inspect Targets"}</button>` : ""}
                    </div>
                    <div class="subdetail">${escapeHtml(s.reason)}</div>
                    ${junctionsHtml}
                  </td>
                  <td><button class="btn btn-ghost btn-sm" type="button" data-open-path="${escapeHtml(s.path)}">Open</button></td>
                </tr>
              `;
            }).join("")}
          </tbody>
        </table>
      </div>
    `;
  }

  function renderLogsTab() {
    const items = state.report.logs.filter((l) =>
      matchesSearch(l.name, l.status, l.path, l.reason)
    );

    if (items.length === 0) {
      els.tabContent.innerHTML = `<div class="empty-state">No log files found under Logs\\.</div>`;
      return;
    }

    els.tabContent.innerHTML = `
      <div class="section-card">
        <div class="section-card-header">
          <div>
            <h3>Logs (${items.length})</h3>
            <div class="subdetail">Threshold: ${state.report.logAgeDays} day(s) or older.</div>
          </div>
          <button id="selectOldLogsBtn" class="btn btn-secondary btn-sm" type="button">Select Older Than ${state.report.logAgeDays} Days</button>
        </div>
        <table class="data-table">
          <thead>
            <tr>
              <th style="width:40px">Pick</th>
              <th>Log File</th>
              <th>Status</th>
              <th>Age</th>
              <th>Size</th>
              <th>Last Modified</th>
            </tr>
          </thead>
          <tbody>
            ${items.map((l) => `
              <tr>
                <td><input type="checkbox" data-candidate-id="${escapeHtml(l.id)}" ${isEffectivelySelected(l.id) ? "checked" : ""}></td>
                <td>
                  <strong class="mono">${escapeHtml(l.name)}</strong>
                  <div class="subdetail mono">${escapeHtml(l.path)}</div>
                </td>
                <td>${renderStatusBadge(l.status)}</td>
                <td class="num">${l.ageDays} d</td>
                <td class="num"><strong>${escapeHtml(l.sizeFormatted)}</strong></td>
                <td class="num">${new Date(l.lastModified).toLocaleString()}</td>
              </tr>
            `).join("")}
          </tbody>
        </table>
      </div>
    `;
  }

  function renderLocalDbTab() {
    const r = state.report;
    const dbs = r.allLocalDbs.filter((d) =>
      matchesSearch(d.databaseName, d.stateDesc, d.linkedConfigKey, d.physicalFiles.join(" "))
    );

    if (!r.localDbChecked) {
      els.tabContent.innerHTML = `<div class="empty-state">${escapeHtml(r.localDbWarning || "LocalDB inspection was skipped or unavailable.")}</div>`;
      return;
    }

    if (dbs.length === 0) {
      els.tabContent.innerHTML = `<div class="empty-state">No LocalDB databases found pointing inside ${escapeHtml(r.rootPath)}\\XPPConfig.</div>`;
      return;
    }

    els.tabContent.innerHTML = `
      <div class="section-card">
        <div class="section-card-header">
          <div>
            <h3>Scoped SQL LocalDB Databases (${dbs.length})</h3>
            <div class="subdetail">Strictly scoped to databases whose physical files live under XPPConfig\\. Unrelated LocalDB databases are never shown or touched.</div>
          </div>
        </div>
        <table class="data-table">
          <thead>
            <tr>
              <th style="width:40px">Drop</th>
              <th>Database Name</th>
              <th>State</th>
              <th>Linked Config Key</th>
              <th>Physical Files (.mdf / .ldf)</th>
            </tr>
          </thead>
          <tbody>
            ${dbs.map((d) => {
              const ghostId = `ghostdb:${d.databaseName}`;
              const checkbox = d.isGhost
                ? `<input type="checkbox" data-candidate-id="${escapeHtml(ghostId)}" ${isEffectivelySelected(ghostId) ? "checked" : ""}>`
                : `<span class="muted" title="Managed via Environments & XRef DBs tab">--</span>`;
              return `
                <tr class="${d.isRestoring ? "row-protected" : ""}">
                  <td>${checkbox}</td>
                  <td><strong class="mono">${escapeHtml(d.databaseName)}</strong></td>
                  <td>
                    ${d.isGhost ? '<span class="badge badge-danger">Ghost (Missing Files)</span>' : renderStatusBadge(d.isRestoring ? "Restoring" : "Active", d.stateDesc)}
                  </td>
                  <td class="mono">${escapeHtml(d.linkedConfigKey || "-")}</td>
                  <td class="mono" style="font-size:12px">${d.physicalFiles.map((f) => escapeHtml(f)).join("<br>")}</td>
                </tr>
              `;
            }).join("")}
          </tbody>
        </table>
      </div>
    `;
  }

  function renderStatusBadge(status, customLabel) {
    const label = customLabel || status;
    switch (status) {
      case "Orphaned":
      case "OrphanedXRef":
      case "BrokenTarget":
      case "BrokenVersionRef":
      case "Ghost":
        return `<span class="badge badge-danger">${escapeHtml(label)}</span>`;
      case "Superseded":
      case "SupersededOnly":
      case "OldLog":
        return `<span class="badge badge-citrus">${escapeHtml(label)}</span>`;
      case "Shared":
        return `<span class="badge badge-sky">${escapeHtml(label)}</span>`;
      case "Restoring":
        return `<span class="badge badge-violet">Protected: ${escapeHtml(label)}</span>`;
      case "Active":
      case "InUse":
        return `<span class="badge badge-emerald">${escapeHtml(label)}</span>`;
      default:
        return `<span class="badge badge-muted">${escapeHtml(label)}</span>`;
    }
  }

  async function showDryRunModal() {
    if (!state.report || !state.simulation) return;

    openModal("Dry-Run Preview (Zero Disk Changes)", `<div class="loading-state">Simulating cleanup plan...</div>`, "");

    try {
      const res = await fetch("/api/delete", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          path: state.report.rootPath,
          logAgeDays: state.report.logAgeDays,
          skipLocalDb: els.skipLocalDbToggle.checked,
          selectedIds: Array.from(state.selectedIds),
          autoIncludeCascade: state.autoIncludeCascade,
          permanent: false,
          dryRun: true,
          force: false
        })
      });
      const data = await res.json();
      if (!res.ok) throw new Error(data.error || `HTTP ${res.status}`);

      const warningsHtml = data.warnings.length > 0
        ? `<div class="alert-banner" style="margin-top:0;margin-bottom:12px">${data.warnings.map((w) => `<div>&bull; ${escapeHtml(w)}</div>`).join("")}</div>`
        : "";

      const rows = data.results.map((r) => `
        <div class="modal-list-row">
          <div>
            <strong>${escapeHtml(r.name)}</strong> <span class="chip">${escapeHtml(r.category)}</span>
            <div class="subdetail">${escapeHtml(r.actionTaken)}</div>
            ${r.error ? `<div class="subdetail" style="color:var(--danger)">${escapeHtml(r.error)}</div>` : ""}
          </div>
          <div class="num"><strong>${escapeHtml(r.bytesFreedFormatted)}</strong></div>
        </div>
      `).join("");

      els.modalBody.innerHTML = `
        ${warningsHtml}
        <p><strong>Planned Space Reclaimed:</strong> ${escapeHtml(data.totalBytesFreedFormatted)} •
           <strong>DBs to Detach:</strong> ${data.detachedDatabaseCount} •
           <strong>Ghost DBs to Drop:</strong> ${data.droppedDatabaseCount} •
           <strong>Junctions to Unlink:</strong> ${data.unlinkedJunctionCount}</p>
        <div class="modal-list">${rows}</div>
      `;
      els.modalFooter.innerHTML = `<button id="modalDoneBtn" class="btn btn-primary" type="button">Close</button>`;
      document.getElementById("modalDoneBtn").addEventListener("click", closeModal);
    } catch (err) {
      els.modalBody.innerHTML = `<div class="empty-state">${escapeHtml(err.message)}</div>`;
      els.modalFooter.innerHTML = `<button id="modalDoneBtn" class="btn btn-secondary" type="button">Close</button>`;
      document.getElementById("modalDoneBtn").addEventListener("click", closeModal);
    }
  }

  function showConfirmCleanModal() {
    if (!state.report || !state.simulation) return;
    const sim = state.simulation;
    const vsWarning = state.report.visualStudioRunning
      ? `<div class="alert-banner alert-error" style="margin-top:0;margin-bottom:12px">
           <strong>Visual Studio is running!</strong> Close Visual Studio before deleting active configurations or LocalDB databases to avoid file lock errors.
         </div>`
      : "";

    const warningsList = sim.warnings.length > 0
      ? `<div class="alert-banner" style="margin-top:0;margin-bottom:12px">
           ${sim.warnings.map((w) => `<div>&bull; ${escapeHtml(w)}</div>`).join("")}
           <label style="display:inline-flex;align-items:center;gap:6px;margin-top:8px;font-weight:600;cursor:pointer">
             <input id="forceOverrideCheck" type="checkbox">
             <span>Force override protected/in-use guards (not recommended)</span>
           </label>
         </div>`
      : "";

    const candidateMap = new Map(state.report.candidates.map((c) => [c.id, c]));
    const itemsHtml = sim.effectiveSelectedIds.map((id) => {
      const c = candidateMap.get(id);
      if (!c) return "";
      const cascaded = isCascadedOnly(id);
      return `
        <div class="modal-list-row">
          <div>
            <strong>${escapeHtml(c.name)}</strong> <span class="chip">${escapeHtml(c.category)}</span>
            ${cascaded ? '<span class="badge badge-citrus">Cascaded</span>' : ""}
            <div class="subdetail mono">${escapeHtml(c.path)}</div>
          </div>
          <div class="num"><strong>${escapeHtml(c.sizeFormatted)}</strong></div>
        </div>
      `;
    }).join("");

    const bodyHtml = `
      ${vsWarning}
      ${warningsList}
      <p><strong>${sim.effectiveSelectedIds.length} item(s)</strong> will be cleaned, reclaiming <strong>${escapeHtml(sim.totalReclaimFormatted)}</strong>.</p>
      <label class="radio-card">
        <input type="radio" name="deleteMode" value="recycle" checked>
        <div>
          <strong>Send to Windows Recycle Bin (Safer)</strong>
          <div class="subdetail">Junctions are unlinked safely first. Note: multi-GB .mdf or Packages folders may exceed Windows Recycle Bin size quota and fail with an error rather than deleting silently.</div>
        </div>
      </label>
      <label class="radio-card danger-card">
        <input type="radio" name="deleteMode" value="permanent">
        <div>
          <strong>Permanent Delete (Immediate Disk Space Recovery)</strong>
          <div class="subdetail">Bypass Recycle Bin and free disk space immediately. LocalDB databases are detached first and NTFS junctions are unlinked safely without touching target source repositories.</div>
        </div>
      </label>
      <div class="modal-list">${itemsHtml}</div>
    `;

    const footerHtml = `
      <button id="confirmCancelBtn" class="btn btn-ghost" type="button">Cancel</button>
      <button id="confirmExecuteBtn" class="btn btn-danger" type="button">Execute Cleanup</button>
    `;

    openModal("Confirm UDE Storage Cleanup", bodyHtml, footerHtml);
    document.getElementById("confirmCancelBtn").addEventListener("click", closeModal);
    document.getElementById("confirmExecuteBtn").addEventListener("click", executeCleanupFromModal);
  }

  async function executeCleanupFromModal() {
    const permanent = document.querySelector('input[name="deleteMode"]:checked')?.value === "permanent";
    const force = Boolean(document.getElementById("forceOverrideCheck")?.checked);
    const execBtn = document.getElementById("confirmExecuteBtn");
    execBtn.disabled = true;
    execBtn.textContent = "Cleaning...";

    try {
      const res = await fetch("/api/delete", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          path: state.report.rootPath,
          logAgeDays: state.report.logAgeDays,
          skipLocalDb: els.skipLocalDbToggle.checked,
          selectedIds: Array.from(state.selectedIds),
          autoIncludeCascade: state.autoIncludeCascade,
          permanent,
          dryRun: false,
          force
        })
      });
      const report = await res.json();
      if (!res.ok) throw new Error(report.error || `HTTP ${res.status}`);

      const rows = report.results.map((r) => `
        <div class="modal-list-row">
          <div>
            <strong>${escapeHtml(r.name)}</strong> <span class="badge ${r.succeeded ? "badge-emerald" : "badge-danger"}">${r.succeeded ? "OK" : "Error"}</span>
            <div class="subdetail">${escapeHtml(r.actionTaken)}</div>
            ${r.error ? `<div class="subdetail" style="color:var(--danger)">${escapeHtml(r.error)}</div>` : ""}
          </div>
          <div class="num"><strong>${escapeHtml(r.bytesFreedFormatted)}</strong></div>
        </div>
      `).join("");

      els.modalTitle.textContent = "Cleanup Execution Report";
      els.modalBody.innerHTML = `
        <p><strong>Mode:</strong> ${report.permanent ? "Permanent Delete" : "Recycle Bin"} •
           <strong>Succeeded:</strong> ${report.succeededCount} •
           <strong>Failed:</strong> ${report.failedCount} •
           <strong>Skipped:</strong> ${report.skippedCount}</p>
        <p><strong>Space Freed:</strong> <span style="color:var(--emerald);font-weight:700">${escapeHtml(report.totalBytesFreedFormatted)}</span> •
           <strong>DBs Detached:</strong> ${report.detachedDatabaseCount} •
           <strong>Junctions Unlinked:</strong> ${report.unlinkedJunctionCount}</p>
        <div class="modal-list">${rows}</div>
      `;
      els.modalFooter.innerHTML = `<button id="reportDoneBtn" class="btn btn-primary" type="button">Done</button>`;
      document.getElementById("reportDoneBtn").addEventListener("click", closeModal);

      state.selectedIds.clear();
      await loadAnalysis();
    } catch (err) {
      els.modalBody.innerHTML = `<div class="empty-state">${escapeHtml(err.message)}</div>`;
      els.modalFooter.innerHTML = `<button id="reportDoneBtn" class="btn btn-secondary" type="button">Close</button>`;
      document.getElementById("reportDoneBtn").addEventListener("click", closeModal);
    }
  }

  async function downloadPsScript() {
    if (!state.report || !state.simulation) return;
    try {
      const res = await fetch("/api/export-script", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          path: state.report.rootPath,
          logAgeDays: state.report.logAgeDays,
          skipLocalDb: els.skipLocalDbToggle.checked,
          selectedIds: Array.from(state.selectedIds),
          autoIncludeCascade: state.autoIncludeCascade,
          permanent: false
        })
      });
      if (!res.ok) throw new Error(`HTTP ${res.status}`);
      const text = await res.text();
      const blob = new Blob([text], { type: "text/plain;charset=utf-8" });
      const url = URL.createObjectURL(blob);
      const a = document.createElement("a");
      a.href = url;
      a.download = "Clean-D365Ude.ps1";
      document.body.appendChild(a);
      a.click();
      a.remove();
      URL.revokeObjectURL(url);
    } catch (err) {
      showAlert(`Failed to export script: ${err.message}`, true);
    }
  }

  async function openFolder(targetPath) {
    if (!state.report || !targetPath) return;
    try {
      await fetch("/api/open-folder", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({
          rootPath: state.report.rootPath,
          targetPath
        })
      });
    } catch {
      // Ignore opener errors
    }
  }

  function openModal(title, bodyHtml, footerHtml) {
    els.modalTitle.textContent = title;
    els.modalBody.innerHTML = bodyHtml;
    els.modalFooter.innerHTML = footerHtml;
    els.modalOverlay.classList.remove("hidden");
  }

  function closeModal() {
    els.modalOverlay.classList.add("hidden");
  }

  function showAlert(msg, isError) {
    els.alertBanner.textContent = msg;
    els.alertBanner.classList.remove("hidden");
    els.alertBanner.classList.toggle("alert-error", Boolean(isError));
  }

  function hideAlert() {
    els.alertBanner.classList.add("hidden");
  }

  function formatBytes(bytes) {
    if (bytes <= 0) return "0 B";
    const units = ["B", "KB", "MB", "GB", "TB"];
    let val = bytes;
    let idx = 0;
    while (val >= 1024 && idx < units.length - 1) {
      val /= 1024;
      idx++;
    }
    return idx === 0 ? `${bytes} B` : `${val.toFixed(2)} ${units[idx]}`;
  }

  function escapeHtml(str) {
    if (str === null || str === undefined) return "";
    return String(str)
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;")
      .replace(/'/g, "&#39;");
  }
})();
