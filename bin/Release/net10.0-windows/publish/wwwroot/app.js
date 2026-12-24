(() => {
  const DEMO_USER = "user123";
  const DEMO_PASS = "user123";

  const ICONS = {
    crosshair: `<svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><circle cx="12" cy="12" r="9"></circle><line x1="12" y1="2" x2="12" y2="6"></line><line x1="12" y1="18" x2="12" y2="22"></line><line x1="2" y1="12" x2="6" y2="12"></line><line x1="18" y1="12" x2="22" y2="12"></line></svg>`,
    swords: `<svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><polyline points="14.5 17.5 3 6 3 3 6 3 17.5 14.5"></polyline><line x1="13" y1="19" x2="19" y2="13"></line><line x1="16" y1="16" x2="20" y2="20"></line><polyline points="14.5 6.5 18 3 21 3 21 6 17.5 9.5"></polyline></svg>`,
    star: `<svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><polygon points="12 2 15.09 8.26 22 9.27 17 14.14 18.18 21.02 12 17.77 5.82 21.02 7 14.14 2 9.27 8.91 8.26 12 2"></polygon></svg>`,
    gauge: `<svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M12 14l4-4"></path><path d="M3.34 19a10 10 0 1 1 17.32 0"></path></svg>`,
    flag: `<svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M4 15s1-1 4-1 5 2 8 2 4-1 4-1V3s-1 1-4 1-5-2-8-2-4 1-4 1z"></path><line x1="4" y1="22" x2="4" y2="15"></line></svg>`,
    shield: `<svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2"><path d="M12 22s8-4 8-10V5l-8-3-8 3v7c0 6 8 10 8 10z"></path></svg>`
  };

  // DOM elements
  const loginScreen = document.getElementById("login-screen");
  const dashboardScreen = document.getElementById("dashboard-screen");
  const loginForm = document.getElementById("login-form");
  const loginCard = document.getElementById("login-card");
  const loginInput = document.getElementById("login-input");
  const passwordInput = document.getElementById("password-input");
  const togglePasswordBtn = document.getElementById("toggle-password");
  const loginError = document.getElementById("login-error");
  const loginErrorText = document.getElementById("login-error-text");
  const lockClock = document.getElementById("lock-clock");
  const dashClock = document.getElementById("dash-clock");

  const activeUsername = document.getElementById("active-username");
  const sessionTimerEl = document.getElementById("session-timer");
  const logoutBtn = document.getElementById("logout-btn");
  const searchInput = document.getElementById("search-input");
  const searchClearBtn = document.getElementById("search-clear");
  const categoryFilters = document.getElementById("category-filters");
  const rescanBtn = document.getElementById("rescan-btn");
  const gamesGrid = document.getElementById("games-grid");
  const gamesEmpty = document.getElementById("games-empty");
  const gamesEmptyText = document.getElementById("games-empty-text");
  const resetFiltersBtn = document.getElementById("reset-filters-btn");

  const launchModal = document.getElementById("launch-modal");
  const modalBadge = document.getElementById("modal-badge");
  const modalGameTitle = document.getElementById("modal-game-title");
  const modalGameDesc = document.getElementById("modal-game-desc");
  const modalProgress = document.getElementById("modal-progress");
  const modalStatusText = document.getElementById("modal-status-text");
  const modalCloseBtn = document.getElementById("modal-close-btn");
  const kioskToast = document.getElementById("kiosk-toast");

  let toastInterval = null;

  let games = [];
  let gamesLoaded = false;
  let activeCategory = "Barchasi";
  let searchQuery = "";
  let sessionSeconds = 0;
  let sessionInterval = null;
  let launchInterval = null;

  function hasWebViewHost() {
    return Boolean(window.chrome && window.chrome.webview);
  }

  function extractSteamAppId(value) {
    const match = String(value || "").match(/(?:rungameid\/|applaunch\s+)(\d+)/i);
    return match ? match[1] : "";
  }

  function normalizeLaunchType(game) {
    const raw = String(game.launchType || "").trim().toLowerCase();
    if (raw === "steam") return "steam";
    if (raw === "launcher" || raw === "tlauncher" || raw === "jar") return "launcher";
    if (raw === "exe" || raw === "direct" || raw === "path") return "exe";

    const exe = String(game.executablePath || "").trim();
    const appId = String(game.steamAppId || "").trim() || extractSteamAppId(exe);
    if (appId || /^steam:\/\//i.test(exe)) return "steam";
    if (/\.jar$/i.test(exe)) return "launcher";
    return "exe";
  }

  function showToast(message, isError) {
    if (!kioskToast) return;
    if (toastInterval !== null) {
      clearInterval(toastInterval);
      toastInterval = null;
    }

    kioskToast.textContent = message;
    kioskToast.classList.toggle("is-error", Boolean(isError));
    kioskToast.hidden = false;

    toastInterval = setInterval(() => {
      kioskToast.hidden = true;
      if (toastInterval !== null) {
        clearInterval(toastInterval);
        toastInterval = null;
      }
    }, 6500);
  }

  function postToHost(payload) {
    if (hasWebViewHost()) {
      window.chrome.webview.postMessage(payload);
    }
  }

  function escapeHtml(text) {
    const div = document.createElement("div");
    div.textContent = text ?? "";
    return div.innerHTML;
  }

  function formatTime(totalSeconds) {
    const hrs = String(Math.floor(totalSeconds / 3600)).padStart(2, "0");
    const mins = String(Math.floor((totalSeconds % 3600) / 60)).padStart(2, "0");
    const secs = String(totalSeconds % 60).padStart(2, "0");
    return `${hrs}:${mins}:${secs}`;
  }

  function updateClocks() {
    const now = new Date();
    const formatted = now.toLocaleTimeString("uz-UZ", {
      hour12: false,
      hour: "2-digit",
      minute: "2-digit",
      second: "2-digit"
    });
    lockClock.textContent = formatted;
    dashClock.textContent = formatted;
  }

  function startSessionTimer() {
    stopSessionTimer();
    sessionSeconds = 0;
    sessionTimerEl.textContent = "00:00:00";
    sessionInterval = setInterval(() => {
      sessionSeconds += 1;
      sessionTimerEl.textContent = formatTime(sessionSeconds);
    }, 1000);
  }

  function stopSessionTimer() {
    if (sessionInterval !== null) {
      clearInterval(sessionInterval);
      sessionInterval = null;
    }
  }

  function showError(message) {
    loginErrorText.textContent = message;
    loginError.hidden = false;
    loginCard.classList.remove("shake");
    void loginCard.offsetWidth;
    loginCard.classList.add("shake");
  }

  function clearError() {
    loginError.hidden = true;
  }

  function setActiveCategoryUI(category) {
    activeCategory = category;
    categoryFilters.querySelectorAll(".cat-btn").forEach((el) => {
      el.classList.toggle("active", el.dataset.category === category);
    });
  }

  function resetDashboardFilters() {
    setActiveCategoryUI("Barchasi");
    searchQuery = "";
    searchInput.value = "";
    searchClearBtn.hidden = true;
  }

  async function loadGames() {
    if (hasWebViewHost()) {
      postToHost({ type: "get_games" });
      return;
    }

    await loadGamesFromJson();
  }

  async function loadGamesFromJson() {
    try {
      const response = await fetch("games.json", { cache: "no-store" });
      if (!response.ok) {
        throw new Error(`HTTP ${response.status}`);
      }
      const data = await response.json();
      games = Array.isArray(data) ? data : [];
      gamesLoaded = true;
    } catch (err) {
      games = [];
      gamesLoaded = false;
      gamesEmptyText.textContent = `O'yinlar ro'yxatini (games.json) yuklab bo'lmadi: ${err.message}`;
    }
    renderGames();
  }

  function switchToDashboard(username) {
    activeUsername.textContent = username;
    clearError();
    resetDashboardFilters();
    loginScreen.hidden = true;
    dashboardScreen.hidden = false;
    startSessionTimer();
    renderGames();
    postToHost({ type: "session_started", user: username });
  }

  function lockToLogin() {
    closeLaunchModal();
    stopSessionTimer();
    sessionSeconds = 0;
    sessionTimerEl.textContent = "00:00:00";
    resetDashboardFilters();
    dashboardScreen.hidden = true;
    loginScreen.hidden = false;
    loginInput.value = "";
    passwordInput.value = "";
    passwordInput.type = "password";
    clearError();
    loginInput.focus();
    postToHost({ type: "session_locked" });
  }

  function renderGames() {
    const query = searchQuery.trim().toLowerCase();
    const filtered = games.filter((game) => {
      const matchesCategory = activeCategory === "Barchasi" || game.category === activeCategory;
      const matchesQuery =
        query === "" ||
        game.title.toLowerCase().includes(query) ||
        (game.description && game.description.toLowerCase().includes(query)) ||
        (game.tag && game.tag.toLowerCase().includes(query)) ||
        (game.source && game.source.toLowerCase().includes(query));
      return matchesCategory && matchesQuery;
    });

    gamesGrid.innerHTML = "";

    if (filtered.length === 0) {
      gamesEmpty.hidden = false;
      if (gamesLoaded) {
        gamesEmptyText.textContent = "Tanlangan kategoriya yoki qidiruv bo'yicha o'yin topilmadi.";
      }
      return;
    }

    gamesEmpty.hidden = true;

    filtered.forEach((game, index) => {
      const card = document.createElement("article");
      card.className = "game-card";
      card.style.animationDelay = `${Math.min(index, 12) * 35}ms`;

      const hasExe = Boolean(game.executablePath && game.executablePath.trim().length > 0);
      const isInstalled = game.isInstalled !== undefined ? game.isInstalled : hasExe;
      const launchType = normalizeLaunchType(game);
      const sourceLabel = launchType === "steam"
        ? "STEAM"
        : game.source && game.source !== "Demo"
          ? game.source.toUpperCase()
          : (hasExe ? "TAYYOR" : "DEMO");

      const fallbackSvg = ICONS[game.icon] || ICONS.crosshair;
      const accent = escapeHtml(game.accentColor || "#22d3ee");
      const bannerHtml = game.bannerUrl
        ? `<img class="game-banner-img" src="${escapeHtml(game.bannerUrl)}" alt="" loading="lazy" />`
        : "";
      const iconHtml = game.iconUrl
        ? `<img class="game-icon-img" src="${escapeHtml(game.iconUrl)}" alt="" />`
        : fallbackSvg;

      card.innerHTML = `
        <div class="game-banner" style="background: ${escapeHtml(game.gradient)}">
          ${bannerHtml}
          <div class="game-banner-top">
            <span class="game-cat-tag">${escapeHtml(game.category)}</span>
            <span class="game-mode-tag ${isInstalled ? "" : "game-mode-demo"}">${escapeHtml(sourceLabel)}</span>
          </div>
          <div class="game-banner-icon" style="color: ${accent}; border-color: ${accent}66">
            ${iconHtml}
          </div>
          <span class="game-emblem">${escapeHtml(game.emblem)}</span>
        </div>
        <div class="game-body">
          <div>
            <h3 class="game-title">${escapeHtml(game.title)}</h3>
            <p class="game-meta">${escapeHtml(game.tag)}</p>
            <p class="game-desc">${escapeHtml(game.description)}</p>
          </div>
          <button type="button" class="btn-play" data-game-id="${escapeHtml(game.id)}">
            <svg width="16" height="16" viewBox="0 0 24 24" fill="currentColor">
              <polygon points="6 3 20 12 6 21 6 3"></polygon>
            </svg>
            <span>O'YNASH</span>
          </button>
        </div>
      `;

      gamesGrid.appendChild(card);
    });
  }

  function clearLaunchTimer() {
    if (launchInterval !== null) {
      clearInterval(launchInterval);
      launchInterval = null;
    }
  }

  function showModalError(badge, description, status) {
    modalBadge.classList.add("is-error");
    modalBadge.textContent = badge;
    modalProgress.style.width = "100%";
    if (description) modalGameDesc.textContent = description;
    modalStatusText.textContent = status;
  }

  function openLaunchModal(game) {
    clearLaunchTimer();

    const launchType = normalizeLaunchType(game);
    const exePath = (game.executablePath || "").trim();
    const steamAppId = String(game.steamAppId || "").trim() || extractSteamAppId(exePath);
    const hostAvailable = hasWebViewHost();
    const canLaunchInHost = hostAvailable && (
      launchType === "steam" ? steamAppId.length > 0 : exePath.length > 0
    );

    modalBadge.classList.remove("is-error");
    modalBadge.textContent = launchType === "steam"
      ? "STEAM ORQALI ISHGA TUSHIRILMOQDA"
      : launchType === "launcher"
        ? "LAUNCHER ORQALI ISHGA TUSHIRILMOQDA"
        : "O'YIN ISHGA TUSHIRILMOQDA";
    modalGameTitle.textContent = game.title;
    modalProgress.style.width = "15%";
    modalGameDesc.textContent = "Tizim o'yin muhitini tayyorlamoqda...";
    modalStatusText.textContent = "Tekshirilmoqda...";
    launchModal.hidden = false;

    // Configuration errors that cannot be sent to the host.
    if (hostAvailable && launchType === "steam" && steamAppId.length === 0 && exePath.length === 0) {
      showModalError(
        "SOZLAMA XATOSI",
        "Steam orqali ishga tushirish uchun games.json da \"steamAppId\" (masalan \"730\") yoki \"steam://rungameid/...\" ko'rsatilishi kerak.",
        "steamAppId ko'rsatilmagan."
      );
      return;
    }

    if (canLaunchInHost) {
      modalGameDesc.textContent = launchType === "steam"
        ? `Steam kutubxonasidan ishga tushirilmoqda (App ID ${steamAppId})...`
        : `Kompyuterdagi fayl ishga tushirilmoqda: ${exePath}`;
      modalStatusText.textContent = launchType === "steam"
        ? `steam://rungameid/${steamAppId}`
        : exePath;
      modalProgress.style.width = "65%";
      postToHost({
        type: "launch_game",
        game: game.title,
        gameId: game.id,
        launchType: launchType,
        executablePath: exePath,
        arguments: game.arguments || "",
        workingDirectory: game.workingDirectory || "",
        steamAppId: steamAppId
      });
      return;
    }

    // Demo/browser mode (no WebView2 host): simulate preparation.
    modalGameDesc.textContent =
      "Demo rejim: bu o'yin kompyuterda o'rnatilmagan (yoki games.json da executablePath / steamAppId bo'sh).";
    modalStatusText.textContent = "O'yin fayllari tekshirilmoqda...";
    const demoType = launchType;

    let progress = 15;
    launchInterval = setInterval(() => {
      progress += 22;
      if (progress >= 100) {
        progress = 100;
        modalProgress.style.width = "100%";
        modalBadge.textContent = "DEMO TAYYOR";
        modalStatusText.textContent = `${game.title} demo rejimida tayyor.`;
        clearLaunchTimer();
        return;
      }

      modalProgress.style.width = `${progress}%`;
      if (progress >= 55) {
        modalStatusText.textContent = "Grafik profil va tarmoq sozlamalari tayyorlanmoqda...";
      }
    }, 220);

    if (!hostAvailable) {
      postToHost({
        type: "launch_game",
        game: game.title,
        launchType: demoType,
        executablePath: exePath,
        arguments: game.arguments || "",
        workingDirectory: game.workingDirectory || "",
        steamAppId: steamAppId
      });
    }
  }

  function closeLaunchModal() {
    clearLaunchTimer();
    launchModal.hidden = true;
  }

  // Receive updates from C# host
  if (hasWebViewHost()) {
    window.chrome.webview.addEventListener("message", (event) => {
      const data = event.data;
      if (!data || typeof data !== "object") return;

      if (data.type === "games_loaded" && Array.isArray(data.games)) {
        games = data.games;
        gamesLoaded = true;
        renderGames();
      } else if (data.type === "launch_result") {
        clearLaunchTimer();
        if (data.ok) {
          modalBadge.classList.remove("is-error");
          modalBadge.textContent = "ISHGA TUSHIRILDI";
          modalProgress.style.width = "100%";
          modalStatusText.textContent = data.message || `${data.game} ochildi.`;
        } else {
          modalBadge.classList.add("is-error");
          modalBadge.textContent = "ISHGA TUSHIRISHDA XATO";
          modalProgress.style.width = "100%";
          modalStatusText.textContent = data.message || "Dastur fayli topilmadi.";
        }
      } else if (data.type === "game_exited") {
        closeLaunchModal();
        const reason = String(data.reason || "").trim();
        if (reason) {
          const isError = /aniqlanmadi|xatolik|topilmadi|yig'ilmadi/i.test(reason);
          showToast(data.game ? `${data.game}: ${reason}` : reason, isError);
        }
      }
    });
  }

  // Event listeners
  loginForm.addEventListener("submit", (event) => {
    event.preventDefault();
    const login = loginInput.value.trim();
    const password = passwordInput.value;

    if (login === DEMO_USER && password === DEMO_PASS) {
      switchToDashboard(login);
    } else {
      showError("Login yoki parol noto'g'ri! Iltimos, qayta urinib ko'ring.");
    }
  });

  [loginInput, passwordInput].forEach((input) => {
    input.addEventListener("input", () => {
      if (!loginError.hidden) {
        clearError();
      }
    });
  });

  togglePasswordBtn.addEventListener("click", () => {
    const isPassword = passwordInput.type === "password";
    passwordInput.type = isPassword ? "text" : "password";
  });

  logoutBtn.addEventListener("click", lockToLogin);

  searchInput.addEventListener("input", () => {
    searchQuery = searchInput.value;
    searchClearBtn.hidden = searchQuery.length === 0;
    renderGames();
  });

  searchClearBtn.addEventListener("click", () => {
    searchQuery = "";
    searchInput.value = "";
    searchClearBtn.hidden = true;
    renderGames();
    searchInput.focus();
  });

  resetFiltersBtn.addEventListener("click", () => {
    resetDashboardFilters();
    renderGames();
  });

  categoryFilters.addEventListener("click", (event) => {
    const btn = event.target.closest(".cat-btn");
    if (!btn) return;
    setActiveCategoryUI(btn.dataset.category);
    renderGames();
  });

  rescanBtn.addEventListener("click", () => {
    postToHost({ type: "rescan_games" });
  });

  gamesGrid.addEventListener("click", (event) => {
    const playBtn = event.target.closest(".btn-play");
    if (!playBtn) return;

    const game = games.find((g) => g.id === playBtn.dataset.gameId);
    if (game) {
      openLaunchModal(game);
    }
  });

  modalCloseBtn.addEventListener("click", closeLaunchModal);
  launchModal.addEventListener("click", (event) => {
    if (event.target === launchModal) {
      closeLaunchModal();
    }
  });

  // Disable context menu & protect kiosk hotkeys
  window.addEventListener("contextmenu", (event) => event.preventDefault());

  window.addEventListener("keydown", (event) => {
    const isAdminExit =
      (event.ctrlKey && event.shiftKey && event.code === "KeyQ") ||
      (event.ctrlKey && event.altKey && event.key === "F12");

    if (isAdminExit) {
      event.preventDefault();
      postToHost({ type: "admin_exit" });
      return;
    }

    if (event.key === "Escape" && !launchModal.hidden) {
      event.preventDefault();
      closeLaunchModal();
      return;
    }

    if (
      (event.altKey && event.key === "F4") ||
      (event.altKey && event.key === "Tab") ||
      event.key === "F5" ||
      event.key === "F12" ||
      (event.ctrlKey && (event.code === "KeyR" || event.code === "KeyW"))
    ) {
      event.preventDefault();
    }
  });

  // Initialize
  updateClocks();
  setInterval(updateClocks, 1000);
  loadGames();
  loginInput.focus();
})();
