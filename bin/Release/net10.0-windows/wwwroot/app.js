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

  const CATEGORY_ORDER = ["Shooter / FPS", "Arkada", "Poyga", "Launcherlar"];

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
  const heroUsername = document.getElementById("hero-username");
  const sessionTimerEl = document.getElementById("session-timer");
  const statGamesCount = document.getElementById("stat-games-count");
  const statLaunchersCount = document.getElementById("stat-launchers-count");
  const statSessionValue = document.getElementById("stat-session-value");
  const heroDate = document.getElementById("hero-date");
  const logoutBtn = document.getElementById("logout-btn");
  const searchInput = document.getElementById("search-input");
  const searchClearBtn = document.getElementById("search-clear");
  const categoryFilters = document.getElementById("category-filters");
  const gamesCount = document.getElementById("games-count");
  const librarySub = document.getElementById("library-sub");
  const rescanBtn = document.getElementById("rescan-btn");
  const gamesGrid = document.getElementById("games-grid");
  const gamesEmpty = document.getElementById("games-empty");
  const gamesEmptyText = document.getElementById("games-empty-text");
  const resetFiltersBtn = document.getElementById("reset-filters-btn");

  const launchModal = document.getElementById("launch-modal");
  const modalCard = document.getElementById("modal-card");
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
  let loadError = "";
  let activeCategory = "Barchasi";
  let searchQuery = "";
  let sessionSeconds = 0;
  let sessionInterval = null;
  let launchInterval = null;
  let launchPending = false;
  let pendingLaunchTitle = "";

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

  // Only installed/launchable games are ever shown on the home page.
  function isInstalledGame(game) {
    if (!game || typeof game !== "object") return false;
    if (game.isInstalled === false) return false;

    const exe = String(game.executablePath || "").trim();
    const appId = String(game.steamAppId || "").trim() || extractSteamAppId(exe);
    const launchType = normalizeLaunchType(game);

    if (launchType === "steam") {
      return appId.length > 0 || /^steam:\/\//i.test(exe);
    }
    return exe.length > 0;
  }

  function installedGames() {
    return games.filter(isInstalledGame);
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

    if (heroDate) {
      try {
        heroDate.textContent = now.toLocaleDateString("uz-UZ", {
          weekday: "short",
          day: "numeric",
          month: "long"
        });
      } catch {
        heroDate.textContent = now.toLocaleDateString();
      }
    }
  }

  function startSessionTimer() {
    stopSessionTimer();
    sessionSeconds = 0;
    sessionTimerEl.textContent = "00:00:00";
    if (statSessionValue) statSessionValue.textContent = "00:00:00";
    sessionInterval = setInterval(() => {
      sessionSeconds += 1;
      const formatted = formatTime(sessionSeconds);
      sessionTimerEl.textContent = formatted;
      if (statSessionValue) statSessionValue.textContent = formatted;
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
    searchQuery = "";
    searchInput.value = "";
    searchClearBtn.hidden = true;
    setActiveCategoryUI("Barchasi");
  }

  function renderCategoryTabs() {
    const installed = installedGames();
    const counts = new Map();
    installed.forEach((game) => {
      const category = String(game.category || "Boshqa").trim() || "Boshqa";
      counts.set(category, (counts.get(category) || 0) + 1);
    });

    const categories = Array.from(counts.keys()).sort((a, b) => {
      const ia = CATEGORY_ORDER.indexOf(a);
      const ib = CATEGORY_ORDER.indexOf(b);
      if (ia !== -1 && ib !== -1) return ia - ib;
      if (ia !== -1) return -1;
      if (ib !== -1) return 1;
      return a.localeCompare(b);
    });

    if (activeCategory !== "Barchasi" && !counts.has(activeCategory)) {
      activeCategory = "Barchasi";
    }

    const tabs = [{ category: "Barchasi", count: installed.length }].concat(
      categories.map((category) => ({ category, count: counts.get(category) }))
    );

    categoryFilters.innerHTML = tabs
      .map(
        (tab) => `
          <button type="button" class="cat-btn${tab.category === activeCategory ? " active" : ""}" data-category="${escapeHtml(tab.category)}">
            ${escapeHtml(tab.category)}
            <span class="cat-count">${tab.count}</span>
          </button>`
      )
      .join("");
  }

  function updateHomeStats(installed) {
    const launchers = installed.filter((game) => game.category === "Launcherlar").length;
    const actualGames = Math.max(0, installed.length - launchers);
    if (statGamesCount) statGamesCount.textContent = String(actualGames);
    if (statLaunchersCount) statLaunchersCount.textContent = String(launchers);
    if (librarySub) {
      librarySub.textContent = installed.length > 0
        ? `Kompyuteringizda ${actualGames} ta o'yin va ${launchers} ta launcher topildi`
        : "Faqat kompyuterga o'rnatilgan o'yinlar ko'rsatiladi";
    }
  }

  async function loadGames() {
    if (hasWebViewHost()) {
      postToHost({ type: "get_games" });
      setTimeout(() => {
        if (!gamesLoaded) {
          loadGamesFromJson();
        }
      }, 3000);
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
      loadError = "";
    } catch (err) {
      games = [];
      gamesLoaded = true;
      loadError = `O'yinlar ro'yxatini (games.json) yuklab bo'lmadi: ${err.message}`;
    }
    renderCategoryTabs();
    renderGames();
  }

  function switchToDashboard(username) {
    activeUsername.textContent = username;
    if (heroUsername) heroUsername.textContent = username;
    clearError();
    resetDashboardFilters();
    loginScreen.hidden = true;
    dashboardScreen.hidden = false;
    startSessionTimer();
    renderCategoryTabs();
    renderGames();
    postToHost({ type: "session_started", user: username });
  }

  function lockToLogin() {
    closeLaunchModal();
    stopSessionTimer();
    sessionSeconds = 0;
    sessionTimerEl.textContent = "00:00:00";
    if (statSessionValue) statSessionValue.textContent = "00:00:00";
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
    const installed = installedGames();
    updateHomeStats(installed);

    const query = searchQuery.trim().toLowerCase();
    const filtered = installed.filter((game) => {
      const matchesCategory = activeCategory === "Barchasi" || game.category === activeCategory;
      const matchesQuery =
        query === "" ||
        String(game.title || "").toLowerCase().includes(query) ||
        String(game.description || "").toLowerCase().includes(query) ||
        String(game.tag || "").toLowerCase().includes(query) ||
        String(game.source || "").toLowerCase().includes(query);
      return matchesCategory && matchesQuery;
    });

    gamesGrid.innerHTML = "";
    if (gamesCount) {
      gamesCount.textContent = installed.length > 0
        ? `${filtered.length} / ${installed.length} ta ko'rsatilmoqda`
        : "";
    }

    if (filtered.length === 0) {
      gamesEmpty.hidden = false;
      resetFiltersBtn.hidden = installed.length === 0;
      if (loadError) {
        gamesEmptyText.textContent = loadError;
      } else if (installed.length === 0) {
        gamesEmptyText.textContent =
          "Kompyuterga o'rnatilgan o'yinlar topilmadi. O'yin o'rnatgandan so'ng \"Yangilash\" tugmasini bosing.";
      } else {
        gamesEmptyText.textContent = "Tanlangan kategoriya yoki qidiruv bo'yicha o'yin topilmadi.";
      }
      return;
    }

    gamesEmpty.hidden = true;

    filtered.forEach((game, index) => {
      const card = document.createElement("article");
      card.className = "game-card";
      card.dataset.gameId = game.id;
      card.style.animationDelay = `${Math.min(index, 12) * 35}ms`;

      const launchType = normalizeLaunchType(game);
      const sourceLabel = launchType === "steam"
        ? "STEAM"
        : launchType === "launcher"
          ? "LAUNCHER"
          : game.source
            ? String(game.source).toUpperCase()
            : "TAYYOR";

      const fallbackSvg = ICONS[game.icon] || ICONS.crosshair;
      const accent = escapeHtml(game.accentColor || "#22d3ee");
      card.style.setProperty("--card-accent", accent);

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
            <span class="game-mode-tag">${escapeHtml(sourceLabel)}</span>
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
    clearLaunchTimer();
    launchPending = false;
    modalCard.classList.add("is-error");
    modalBadge.classList.add("is-error");
    modalBadge.textContent = badge;
    modalProgress.classList.remove("is-indeterminate");
    modalProgress.style.width = "100%";
    if (description) modalGameDesc.textContent = description;
    modalStatusText.textContent = status;
    modalCloseBtn.textContent = "YOPISH";
  }

  function setModalProgressIndeterminate() {
    modalProgress.classList.add("is-indeterminate");
    modalProgress.style.width = "";
  }

  function startLaunchStatusRotation(messages) {
    clearLaunchTimer();
    let index = 0;
    launchInterval = setInterval(() => {
      if (!launchPending) {
        clearLaunchTimer();
        return;
      }
      index = (index + 1) % messages.length;
      modalStatusText.textContent = messages[index];
    }, 4200);
  }

  function openLaunchModal(game) {
    clearLaunchTimer();
    launchPending = false;
    pendingLaunchTitle = game.title;

    modalCard.classList.remove("is-error");
    modalBadge.classList.remove("is-error");
    modalProgress.classList.remove("is-indeterminate");
    modalBadge.textContent = "TAYYORLANMOQDA";
    modalGameTitle.textContent = game.title;
    modalGameDesc.textContent = "Tizim o'yin muhitini tayyorlamoqda...";
    modalProgress.style.width = "16%";
    modalStatusText.textContent = "Tekshirilmoqda...";
    modalCloseBtn.textContent = "YOPISH";
    launchModal.hidden = false;

    const launchType = normalizeLaunchType(game);
    const exePath = String(game.executablePath || "").trim();
    const steamAppId = String(game.steamAppId || "").trim() || extractSteamAppId(exePath);
    const hostAvailable = hasWebViewHost();

    // Configuration errors that cannot be sent to the host.
    if (launchType === "steam" && steamAppId.length === 0 && !/^steam:\/\//i.test(exePath)) {
      showModalError(
        "SOZLAMA XATOSI",
        "Steam orqali ishga tushirish uchun games.json da \"steamAppId\" (masalan \"730\") yoki \"steam://rungameid/...\" ko'rsatilishi kerak.",
        "steamAppId ko'rsatilmagan."
      );
      return;
    }

    if (launchType !== "steam" && exePath.length === 0) {
      showModalError(
        "SOZLAMA XATOSI",
        "Bu o'yin uchun \"executablePath\" ko'rsatilmagan. games.json faylini tekshiring.",
        "executablePath bo'sh."
      );
      return;
    }

    if (hostAvailable) {
      launchPending = true;
      modalCloseBtn.textContent = "BEKOR QILISH";
      modalGameDesc.textContent = launchType === "steam"
        ? `Steam kutubxonasidan ishga tushirilmoqda (App ID ${steamAppId})...`
        : launchType === "launcher"
          ? `Launcher ishga tushirilmoqda: ${exePath}`
          : `Kompyuterdagi fayl ishga tushirilmoqda: ${exePath}`;
      modalStatusText.textContent = launchType === "steam"
        ? `steam://rungameid/${steamAppId}`
        : exePath;
      modalProgress.classList.remove("is-indeterminate");
      modalProgress.style.width = "40%";
      setModalProgressIndeterminate();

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

      startLaunchStatusRotation([
        "O'yin jarayoni ishga tushirilmoqda...",
        "O'yin oynasi kutilmoqda...",
        "Oyna ochilgach kiosk yig'iladi va o'yin oldinga chiqadi..."
      ]);
      return;
    }

    // Browser preview (no WebView2 host): simulate preparation only.
    modalGameDesc.textContent =
      "Brauzer ko'rinishi: haqiqiy ishga tushirish faqat MatrixKiosk ilovasida ishlaydi.";
    modalStatusText.textContent = "Demo rejimda tayyorlanmoqda...";
    let progress = 16;
    launchInterval = setInterval(() => {
      progress += 21;
      if (progress >= 100) {
        progress = 100;
        modalProgress.style.width = "100%";
        modalBadge.textContent = "DEMO TAYYOR";
        modalStatusText.textContent = `${game.title} — demo rejimda tayyor.`;
        clearLaunchTimer();
        return;
      }
      modalProgress.style.width = `${progress}%`;
    }, 260);
  }

  function closeLaunchModal() {
    clearLaunchTimer();
    launchPending = false;
    modalCard.classList.remove("is-error");
    modalBadge.classList.remove("is-error");
    modalProgress.classList.remove("is-indeterminate");
    launchModal.hidden = true;
  }

  function requestModalClose() {
    if (launchModal.hidden) return;

    if (launchPending) {
      clearLaunchTimer();
      launchPending = false;
      closeLaunchModal();
      postToHost({ type: "cancel_launch" });
      return;
    }

    closeLaunchModal();
  }

  function isErrorReason(reason) {
    return /aniqlanmadi|xatolik|xato|topilmadi|yig'ilmadi|ochilmadi/i.test(reason);
  }

  // Receive updates from C# host
  if (hasWebViewHost()) {
    window.chrome.webview.addEventListener("message", (event) => {
      const data = event.data;
      if (!data || typeof data !== "object") return;

      if (data.type === "games_loaded" && Array.isArray(data.games)) {
        games = data.games;
        gamesLoaded = true;
        loadError = "";
        renderCategoryTabs();
        renderGames();
      } else if (data.type === "launch_result") {
        if (data.ok) {
          launchPending = true;
          modalCard.classList.remove("is-error");
          modalBadge.classList.remove("is-error");
          modalBadge.textContent = "ISHGA TUSHIRILDI";
          modalGameDesc.textContent = "O'yin oynasi ochilishi kutilmoqda. Oyna paydo bo'lgach kiosk yig'iladi.";
          modalStatusText.textContent = data.message || `${data.game} ishga tushirildi.`;
          modalCloseBtn.textContent = "BEKOR QILISH";
          setModalProgressIndeterminate();
        } else {
          showModalError(
            "ISHGA TUSHIRISHDA XATO",
            data.game ? `${data.game} ishga tushirilmadi.` : "O'yinni ishga tushirib bo'lmadi.",
            data.message || "Noma'lum xato."
          );
        }
      } else if (data.type === "launch_status") {
        if (launchPending) {
          modalGameDesc.textContent = data.message || "O'yin oynasi kutilmoqda...";
        }
      } else if (data.type === "game_started") {
        clearLaunchTimer();
        closeLaunchModal();
        if (data.game) {
          showToast(`${data.game}: o'yin oynasi ochildi.`, false);
        }
      } else if (data.type === "game_exited") {
        clearLaunchTimer();
        closeLaunchModal();
        const reason = String(data.reason || "").trim();
        const title = String(data.game || "").trim();
        if (reason) {
          if (reason === "O'yin yopildi.") {
            showToast(`${title ? `${title} yopildi. ` : ""}Kioskga qaytdingiz.`, false);
          } else {
            let message = reason;
            if (title && !reason.toLowerCase().startsWith(title.toLowerCase())) {
              message = `${title}: ${reason}`;
            }
            showToast(message, isErrorReason(reason));
          }
        } else if (data.game) {
          showToast(`${data.game} yopildi. Kioskga qaytdingiz.`, false);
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
    if (hasWebViewHost()) {
      postToHost({ type: "rescan_games" });
      showToast("O'yinlar qayta skanerlanmoqda...", false);
    } else {
      loadGamesFromJson();
    }
  });

  gamesGrid.addEventListener("click", (event) => {
    const playBtn = event.target.closest(".btn-play");
    if (!playBtn) return;

    const game = games.find((g) => g.id === playBtn.dataset.gameId);
    if (game) {
      openLaunchModal(game);
    }
  });

  modalCloseBtn.addEventListener("click", requestModalClose);
  launchModal.addEventListener("click", (event) => {
    if (event.target === launchModal) {
      requestModalClose();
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
      requestModalClose();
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
  renderCategoryTabs();
  renderGames();
  loadGames();
  loginInput.focus();
})();
