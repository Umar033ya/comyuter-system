(() => {
  const DEMO_USER = "user123";
  const DEMO_PASS = "user123";

  const GAMES = [
    {
      id: "cs2",
      title: "Counter-Strike 2",
      category: "Shooter / FPS",
      meta: "5v5 Taktik FPS • Source 2",
      emblem: "CS2",
      gradient: "linear-gradient(135deg, #0f172a 0%, #0369a1 55%, #f59e0b 120%)"
    },
    {
      id: "dota2",
      title: "Dota 2",
      category: "Arkada",
      meta: "5v5 MOBA Arena • Ranked",
      emblem: "DOTA",
      gradient: "linear-gradient(135deg, #0f172a 0%, #991b1b 60%, #fb7185 120%)"
    },
    {
      id: "gtav",
      title: "GTA V",
      category: "Arkada",
      meta: "Open World Action • Online",
      emblem: "GTA V",
      gradient: "linear-gradient(135deg, #0f172a 0%, #047857 60%, #34d399 120%)"
    },
    {
      id: "nfs",
      title: "Need For Speed",
      category: "Poyga",
      meta: "Arcade Street Racing • Nitro",
      emblem: "NFS",
      gradient: "linear-gradient(135deg, #0f172a 0%, #1d4ed8 60%, #22d3ee 120%)"
    },
    {
      id: "fh5",
      title: "Forza Horizon 5",
      category: "Poyga",
      meta: "Open World Racing • 4K HDR",
      emblem: "FH5",
      gradient: "linear-gradient(135deg, #0f172a 0%, #be185d 55%, #f43f5e 120%)"
    },
    {
      id: "valorant",
      title: "Valorant",
      category: "Shooter / FPS",
      meta: "Taktik Hero Shooter • 240 FPS",
      emblem: "VAL",
      gradient: "linear-gradient(135deg, #0f172a 0%, #be123c 55%, #06b6d4 125%)"
    }
  ];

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

  const activeUsername = document.getElementById("active-username");
  const sessionTimerEl = document.getElementById("session-timer");
  const logoutBtn = document.getElementById("logout-btn");
  const categoryFilters = document.getElementById("category-filters");
  const gamesGrid = document.getElementById("games-grid");

  const launchModal = document.getElementById("launch-modal");
  const modalGameTitle = document.getElementById("modal-game-title");
  const modalProgress = document.getElementById("modal-progress");
  const modalStatusText = document.getElementById("modal-status-text");
  const modalCloseBtn = document.getElementById("modal-close-btn");

  let activeCategory = "Barchasi";
  let sessionSeconds = 0;
  let sessionInterval = null;
  let launchInterval = null;

  function postToHost(payload) {
    if (window.chrome && window.chrome.webview) {
      window.chrome.webview.postMessage(payload);
    }
  }

  function formatTime(totalSeconds) {
    const hrs = String(Math.floor(totalSeconds / 3600)).padStart(2, "0");
    const mins = String(Math.floor((totalSeconds % 3600) / 60)).padStart(2, "0");
    const secs = String(totalSeconds % 60).padStart(2, "0");
    return `${hrs}:${mins}:${secs}`;
  }

  function updateClock() {
    const now = new Date();
    lockClock.textContent = now.toLocaleTimeString("uz-UZ", {
      hour12: false,
      hour: "2-digit",
      minute: "2-digit",
      second: "2-digit"
    });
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

  function switchToDashboard(username) {
    activeUsername.textContent = username;
    clearError();
    loginScreen.hidden = true;
    dashboardScreen.hidden = false;
    startSessionTimer();
    renderGames();
    postToHost({ type: "session_started", user: username });
  }

  function lockToLogin() {
    closeLaunchModal();
    stopSessionTimer();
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
    const filtered = activeCategory === "Barchasi"
      ? GAMES
      : GAMES.filter((game) => game.category === activeCategory);

    gamesGrid.innerHTML = "";

    filtered.forEach((game, index) => {
      const card = document.createElement("article");
      card.className = "game-card";
      card.style.animationDelay = `${index * 45}ms`;

      card.innerHTML = `
        <div class="game-banner" style="background: ${game.gradient}">
          <span class="game-cat-tag">${game.category}</span>
          <span class="game-emblem">${game.emblem}</span>
        </div>
        <div class="game-body">
          <div>
            <h3 class="game-title">${game.title}</h3>
            <p class="game-meta">${game.meta}</p>
          </div>
          <button type="button" class="btn-play" data-game-id="${game.id}">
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

  function openLaunchModal(game) {
    if (launchInterval !== null) {
      clearInterval(launchInterval);
    }

    modalGameTitle.textContent = game.title;
    modalProgress.style.width = "10%";
    modalStatusText.textContent = "O'yin fayllari tekshirilmoqda...";
    launchModal.hidden = false;
    postToHost({ type: "launch_game", game: game.title });

    let progress = 10;
    launchInterval = setInterval(() => {
      progress += 18;
      if (progress >= 100) {
        progress = 100;
        modalProgress.style.width = "100%";
        modalStatusText.textContent = `${game.title} demo rejimida tayyor!`;
        clearInterval(launchInterval);
        launchInterval = null;
        return;
      }

      modalProgress.style.width = `${progress}%`;
      if (progress >= 60) {
        modalStatusText.textContent = "Anti-cheat va grafik profil yuklanmoqda...";
      }
    }, 260);
  }

  function closeLaunchModal() {
    if (launchInterval !== null) {
      clearInterval(launchInterval);
      launchInterval = null;
    }
    launchModal.hidden = true;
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

  categoryFilters.addEventListener("click", (event) => {
    const btn = event.target.closest(".cat-btn");
    if (!btn) return;

    activeCategory = btn.dataset.category;
    categoryFilters.querySelectorAll(".cat-btn").forEach((el) => {
      el.classList.toggle("active", el === btn);
    });
    renderGames();
  });

  gamesGrid.addEventListener("click", (event) => {
    const playBtn = event.target.closest(".btn-play");
    if (!playBtn) return;

    const game = GAMES.find((g) => g.id === playBtn.dataset.gameId);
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

  // Disable right-click context menu & handle kiosk keys
  window.addEventListener("contextmenu", (event) => event.preventDefault());

  window.addEventListener("keydown", (event) => {
    const isAdminExit = event.ctrlKey && event.shiftKey && event.code === "KeyQ";
    if (isAdminExit) {
      event.preventDefault();
      postToHost({ type: "admin_exit" });
      return;
    }

    // Block browser / close hotkeys
    if (
      (event.altKey && event.key === "F4") ||
      event.key === "F5" ||
      event.key === "F12" ||
      (event.ctrlKey && (event.code === "KeyR" || event.code === "KeyW"))
    ) {
      event.preventDefault();
    }
  });

  // Initialize
  updateClock();
  setInterval(updateClock, 1000);
  renderGames();
  loginInput.focus();
})();
