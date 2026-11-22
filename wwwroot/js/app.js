import { InteractionRequiredAuthError, PublicClientApplication } from "@azure/msal-browser";

const state = {
  config: null,
  client: null,
  account: null,
  accessToken: null,
  activeView: "workspace",
  busy: false
};

const $ = (id) => document.getElementById(id);
const esc = (value) => String(value ?? "").replace(/[&<>"']/g, (char) => ({
  "&": "&amp;", "<": "&lt;", ">": "&gt;", "\"": "&quot;", "'": "&#39;"
}[char]));

function showError(message) {
  const banner = $("error-banner");
  banner.textContent = message;
  banner.classList.remove("hidden");
  banner.scrollIntoView({ behavior: "smooth", block: "center" });
}

function hideError() {
  $("error-banner").classList.add("hidden");
  $("error-banner").textContent = "";
}

function toast(message, error = false) {
  const element = document.createElement("div");
  element.className = `toast${error ? " error" : ""}`;
  element.textContent = message;
  $("toast-region").append(element);
  window.setTimeout(() => element.remove(), 4000);
}

function setConnection(label, status = "muted") {
  $("connection-label").textContent = label;
  $("connection-dot").className = `status-dot ${status}`;
}

function setBusy(isBusy) {
  state.busy = isBusy;
  const button = $("ask-button");
  button.disabled = isBusy;
  button.innerHTML = isBusy
    ? '<span>Finding evidence…</span><span class="loading-dot" aria-hidden="true">•••</span>'
    : '<span>Find an answer</span><svg viewBox="0 0 24 24" aria-hidden="true"><path d="M5 12h14M13 6l6 6-6 6"/></svg>';
  $("question-input").disabled = isBusy;
}

function showView(name) {
  state.activeView = name;
  $("workspace-view").classList.toggle("hidden", name !== "workspace");
  $("reviews-view").classList.toggle("hidden", name !== "reviews");
  document.querySelectorAll(".nav-item").forEach((item) => {
    const active = item.dataset.view === name;
    item.classList.toggle("active", active);
    if (active) item.setAttribute("aria-current", "page");
    else item.removeAttribute("aria-current");
  });
  $("topbar-title").textContent = name === "reviews" ? "REVIEW DESK" : "KNOWLEDGE DESK";
  if (name === "reviews" && state.account) loadReviews();
}

async function loadConfig() {
  try {
    const response = await fetch("/ui-config.json", { cache: "no-store" });
    if (!response.ok) throw new Error("UI configuration endpoint is unavailable.");
    state.config = await response.json();
  } catch {
    state.config = { configured: false, message: "The application configuration could not be loaded." };
  }

  if (state.config.authMode === "development" && state.config.configured) {
    state.account = { name: "Local developer" };
    setSignedIn(state.account);
    $("sign-out-button").classList.add("hidden");
    $("setup-banner").querySelector("strong").textContent = "Development-only authentication";
    $("setup-message").textContent = state.config.message;
    $("setup-banner").classList.remove("hidden");
    setConnection("Local development", "error");
    return;
  }

  const configured = state.config.configured && PublicClientApplication;
  if (!configured) {
    $("setup-message").textContent = state.config.message || "Configure the Entra SPA application ID and API scope to enable sign-in.";
    $("setup-banner").classList.remove("hidden");
    $("sign-in-button").disabled = true;
    $("sign-in-button").title = "Entra SPA configuration is required.";
    setConnection("Configuration needed", "error");
    return;
  }

  try {
    state.client = new PublicClientApplication({
      auth: {
        clientId: state.config.clientId,
        authority: `https://login.microsoftonline.com/${encodeURIComponent(state.config.tenantId)}`,
        redirectUri: window.location.origin + "/"
      },
      cache: { cacheLocation: "sessionStorage", storeAuthStateInCookie: false }
    });
    await state.client.initialize();
    const result = await state.client.handleRedirectPromise();
    if (result?.account) state.account = result.account;
    if (!state.account) state.account = state.client.getActiveAccount() || state.client.getAllAccounts()[0] || null;
    if (state.account) {
      state.client.setActiveAccount(state.account);
      setSignedIn(state.account);
      setConnection("API ready", "");
    } else {
      setConnection("Sign in to connect", "muted");
    }
  } catch (error) {
    $("setup-message").textContent = "Microsoft Entra sign-in could not be initialized. Check the SPA registration, tenant, and redirect URI.";
    $("setup-banner").classList.remove("hidden");
    setConnection("Sign-in setup needed", "error");
    console.error("Entra initialization failed", error);
  }
}

function setSignedIn(account) {
  const name = account.name || account.username || "Signed in";
  $("identity-name").textContent = name;
  $("identity-avatar").textContent = name.trim().charAt(0).toUpperCase() || "?";
  $("identity-chip").classList.remove("hidden");
  $("sign-in-button").classList.add("hidden");
  $("sign-out-button").classList.remove("hidden");
  $("setup-banner").classList.add("hidden");
}

async function signIn() {
  if (!state.client || !state.config?.apiScope) return;
  try {
    const result = await state.client.loginPopup({ scopes: [state.config.apiScope], prompt: "select_account" });
    state.account = result.account;
    state.client.setActiveAccount(state.account);
    state.accessToken = result.accessToken || null;
    setSignedIn(state.account);
    setConnection("API ready", "");
    toast("You are signed in. Your API role determines which actions are available.");
  } catch (error) {
    if (error?.errorCode !== "user_cancelled") showError("Sign-in did not complete. Verify the Entra SPA redirect URI, API scope consent, and role assignment.");
    console.error("Entra sign-in failed", error);
  }
}

async function signOut() {
  state.accessToken = null;
  state.account = null;
  if (!state.client) return;
  try {
    await state.client.logoutPopup({ account: state.client.getActiveAccount(), postLogoutRedirectUri: window.location.origin + "/" });
  } catch (error) {
    console.error("Entra sign-out failed", error);
  }
  $("identity-chip").classList.add("hidden");
  $("sign-in-button").classList.remove("hidden");
  $("sign-out-button").classList.add("hidden");
  setConnection("Sign in to connect", "muted");
}

async function getAccessToken() {
  if (state.config?.authMode === "development" && state.config.configured) return "";
  if (!state.client || !state.account || !state.config?.apiScope) throw new Error("Sign in with your organization account to ask a question.");
  if (state.accessToken) return state.accessToken;
  try {
    const result = await state.client.acquireTokenSilent({ account: state.account, scopes: [state.config.apiScope] });
    state.accessToken = result.accessToken;
    return result.accessToken;
  } catch (error) {
    if (error instanceof InteractionRequiredAuthError) {
      const result = await state.client.acquireTokenPopup({ account: state.account, scopes: [state.config.apiScope] });
      state.accessToken = result.accessToken;
      return result.accessToken;
    }
    throw error;
  }
}

async function apiFetch(url, options = {}) {
  const token = await getAccessToken();
  const headers = new Headers(options.headers || {});
  if (token) headers.set("Authorization", `Bearer ${token}`);
  if (options.body) headers.set("Content-Type", "application/json");
  const response = await fetch(url, { ...options, headers, cache: "no-store" });
  if (response.status === 401) {
    state.accessToken = null;
    setConnection("Session expired", "error");
    throw new Error("Your sign-in session expired. Sign in again to continue.");
  }
  if (!response.ok) {
    let detail = `The request failed (${response.status}).`;
    try {
      const problem = await response.json();
      detail = problem.detail || problem.title || detail;
      if (problem.traceId) detail += ` Support trace: ${problem.traceId}.`;
    } catch { /* The response did not contain a problem document. */ }
    if (response.status === 403) detail = "Your account is signed in but does not have the app role required for this action.";
    throw new Error(detail);
  }
  return response.status === 204 ? null : response.json();
}

function renderAssessments(answer) {
  const assessments = [
    { label: "COMPLIANCE VIEW", result: answer.complianceAssessment },
    { label: "OPERATIONAL RISK VIEW", result: answer.riskAssessment }
  ];
  return assessments.map(({ label, result }) => {
    const flags = Array.isArray(result?.flags) ? result.flags : [];
    return `<article class="assessment-card"><span class="assessment-label">${label}</span><p>${esc(result?.summary || "Assessment was not included in the API response.")}</p>${flags.length ? `<div class="flag-row">${flags.map((flag) => `<span class="flag-chip">${esc(flag)}</span>`).join("")}</div>` : ""}</article>`;
  }).join("");
}

function safeSourceLink(source) {
  try {
    const url = new URL(source);
    return url.protocol === "https:" ? url.href : null;
  } catch { return null; }
}

function renderCitations(citations) {
  if (!Array.isArray(citations) || citations.length === 0) return "";
  return `<section class="citation-list"><h3>RETRIEVED SOURCES · ${citations.length}</h3>${citations.map((citation) => {
    const href = safeSourceLink(citation.source);
    const title = esc(citation.title || citation.documentId || "Untitled source");
    const titleMarkup = href ? `<a href="${esc(href)}" target="_blank" rel="noopener noreferrer">${title}</a>` : title;
    const meta = [citation.section, citation.documentId ? `ID ${citation.documentId}` : null].filter(Boolean).join(" · ");
    return `<div class="citation-item"><span class="citation-ref">[${esc(citation.reference)}]</span><div class="citation-copy"><strong>${titleMarkup}</strong><small>${esc(meta || citation.source || "Source metadata not provided")}</small></div><span class="citation-score">${Number.isFinite(citation.searchScore) ? `RANK ${Number(citation.searchScore).toFixed(3)}` : ""}</span></div>`;
  }).join("")}</section>`;
}

function renderAnswer(answer) {
  $("welcome-panel").classList.add("hidden");
  const topics = Array.isArray(answer.topics) ? answer.topics : [];
  const percentage = Math.max(0, Math.min(100, Math.round((Number(answer.confidenceScore) || 0) * 100)));
  const confidenceBucket = Math.round(percentage / 10) * 10;
  const statusClass = answer.status === "Pending" ? "pending" : "notrequired";
  const statusText = answer.status === "Pending" ? "HUMAN REVIEW REQUIRED" : "REVIEW NOT TRIGGERED";
  const intent = esc(answer.intent || "Knowledge request").replaceAll("_", " ");
  const content = esc(answer.answer || "The assistant returned no answer.").replace(/\[(C[1-9]\d*)\]/g, '<span class="citation-mark">[$1]</span>');
  const topicMarkup = topics.length ? `<div class="topic-row">${topics.map((topic) => `<span class="topic-chip">${esc(topic)}</span>`).join("")}</div>` : "";
  $("answer-panel").innerHTML = `
    <div class="answer-head"><div><div class="section-kicker">GROUNDED RESPONSE</div><div class="answer-title">${intent}</div></div><span class="answer-meta">${esc(new Date(answer.createdAt).toLocaleString())}</span></div>
    ${topicMarkup}
    <div class="answer-content">${content}</div>
    ${answer.requiresHumanReview ? `<div class="review-reason"><span class="assessment-label">WHY THIS NEEDS A REVIEWER</span><p>${esc(answer.reviewReason)}</p></div>` : ""}
    <div class="answer-bottom">${renderAssessments(answer)}</div>
    <div class="confidence-row"><span class="confidence-label">EVIDENCE SUFFICIENCY</span><div class="confidence-track" role="progressbar" aria-label="Evidence sufficiency heuristic" aria-valuemin="0" aria-valuemax="100" aria-valuenow="${percentage}"><div class="confidence-fill confidence-${confidenceBucket}"></div></div><span class="confidence-value">${percentage}%</span><span class="review-status ${statusClass}">${statusText}</span></div>
    <p class="confidence-method">${esc(answer.confidenceMethod || "Evidence score is a heuristic, not a probability.")}</p>
    ${renderCitations(answer.citations)}
  `;
  $("answer-panel").classList.remove("hidden");
  $("answer-panel").scrollIntoView({ behavior: "smooth", block: "start" });
}

async function askQuestion() {
  if (state.busy) return;
  hideError();
  const question = $("question-input").value.trim();
  if (question.length < 5) {
    showError("Add a little more detail so the assistant can search for the right evidence.");
    return;
  }
  setBusy(true);
  try {
    const answer = await apiFetch("/api/assistant/queries", { method: "POST", body: JSON.stringify({ question }) });
    renderAnswer(answer);
    setConnection("API ready", "");
  } catch (error) {
    showError(error.message || "The request could not be completed.");
    if (error.message?.includes("signed in")) setConnection("Sign in to connect", "error");
  } finally {
    setBusy(false);
  }
}

function renderReviewCard(answer) {
  const date = new Date(answer.createdAt);
  const citationCount = Array.isArray(answer.citations) ? answer.citations.length : 0;
  const topics = Array.isArray(answer.topics) ? answer.topics.join(", ") : answer.intent;
  const content = esc(answer.answer || "No answer body was returned.");
  return `<article class="review-card" data-query-id="${esc(answer.queryId)}">
    <div class="review-card-top"><strong>${esc(topics || "Knowledge request")}</strong><time>${esc(date.toLocaleString())}</time></div>
    <div class="review-reason">${esc(answer.reviewReason || "Review requested by the workflow.")}</div>
    <div class="review-answer">${content}</div>
    <div class="review-citations">${citationCount} cited source${citationCount === 1 ? "" : "s"} · Evidence heuristic ${Math.round((Number(answer.confidenceScore) || 0) * 100)}%</div>
    <div class="review-assessments">${renderAssessments(answer)}</div>
    ${renderCitations(answer.citations)}
    <div class="review-actions"><button class="button button-outline" type="button" data-review="false">Reject</button><button class="button button-approve" type="button" data-review="true">Approve answer</button></div>
  </article>`;
}

async function loadReviews() {
  $("review-list").innerHTML = '<div class="loading-state">Loading the tenant review queue…</div>';
  $("review-empty").classList.add("hidden");
  try {
    const results = await apiFetch("/api/assistant/reviews");
    const reviews = Array.isArray(results) ? results : [];
    $("review-count").textContent = String(reviews.length);
    $("review-count").classList.toggle("hidden", reviews.length === 0);
    $("review-list").innerHTML = reviews.map(renderReviewCard).join("");
    $("review-empty").classList.toggle("hidden", reviews.length !== 0);
  } catch (error) {
    $("review-list").innerHTML = "";
    showError(error.message || "Could not load the review queue.");
  }
}

async function submitReview(queryId, approve, button) {
  button.disabled = true;
  try {
    await apiFetch(`/api/assistant/queries/${encodeURIComponent(queryId)}/review`, {
      method: "POST",
      body: JSON.stringify({ approve })
    });
    toast(approve ? "Answer approved and audit event recorded." : "Answer rejected and audit event recorded.");
    await loadReviews();
  } catch (error) {
    toast(error.message || "The review could not be recorded.", true);
    button.disabled = false;
  }
}

$("sign-in-button").addEventListener("click", signIn);
$("sign-out-button").addEventListener("click", signOut);
$("ask-button").addEventListener("click", askQuestion);
$("question-input").addEventListener("input", (event) => {
  $("question-length").textContent = `${event.target.value.length} / 4000`;
});
$("question-input").addEventListener("keydown", (event) => {
  if (event.key === "Enter" && !event.shiftKey) {
    event.preventDefault();
    askQuestion();
  }
});
document.querySelectorAll(".prompt-link").forEach((button) => button.addEventListener("click", () => {
  $("question-input").value = button.dataset.prompt || "";
  $("question-input").dispatchEvent(new Event("input"));
  $("question-input").focus();
}));
document.querySelectorAll(".nav-item").forEach((button) => button.addEventListener("click", () => showView(button.dataset.view)));
$("review-list").addEventListener("click", (event) => {
  const button = event.target.closest("button[data-review]");
  if (!button) return;
  const card = button.closest("[data-query-id]");
  if (card) submitReview(card.dataset.queryId, button.dataset.review === "true", button);
});
loadConfig();
