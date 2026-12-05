import { InteractionRequiredAuthError, PublicClientApplication } from "@azure/msal-browser";

const state = {
  config: null,
  client: null,
  account: null,
  accessToken: null,
  activeView: "workspace",
  demoRole: "requester",
  queryController: null,
  busy: false
};

const $ = (id) => document.getElementById(id);
const viewTitles = { workspace: "Knowledge desk", history: "My requests", reviews: "Review desk", documents: "Documents" };
const statusLabels = { Pending: "Awaiting review", Approved: "Approved", Rejected: "Rejected", NotRequired: "Review not required" };
const formatIntent = (intent) => String(intent || "Knowledge request").replaceAll("_", " ");
const formatDate = (date) => new Date(date).toLocaleString([], { dateStyle: "medium", timeStyle: "short" });
const esc = (value) => String(value ?? "").replace(/[&<>"']/g, (char) => ({
  "&": "&amp;", "<": "&lt;", ">": "&gt;", "\"": "&quot;", "'": "&#39;"
}[char]));
const icon = (name) => `<svg aria-hidden="true"><use href="#icon-${name}"/></svg>`;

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
    ? '<span>Running agents…</span><span class="loading-spinner" aria-hidden="true"></span>'
    : `<span>Find an answer</span>${icon("arrow")}`;
  $("question-input").disabled = isBusy;
  document.querySelectorAll(".prompt-link").forEach((prompt) => { prompt.disabled = isBusy; });
  $("demo-role").disabled = isBusy;
  $("switch-to-reviewer").disabled = isBusy;
}

function showView(name) {
  if (!Object.hasOwn(viewTitles, name)) return;
  if (state.demoRole === "reviewer" && (name === "workspace" || name === "history")) name = "reviews";
  hideError();
  state.activeView = name;
  Object.keys(viewTitles).forEach((view) => $(`${view}-view`).classList.toggle("hidden", name !== view));
  document.querySelectorAll(".nav-item").forEach((item) => {
    const active = item.dataset.view === name;
    item.classList.toggle("active", active);
    if (active) item.setAttribute("aria-current", "page");
    else item.removeAttribute("aria-current");
  });
  $("topbar-title").textContent = viewTitles[name];
  if (name === "history") loadHistory();
  if (name === "reviews" && state.account) loadReviews();
  if (name === "documents" && state.account) loadDocuments();
}

async function loadConfig() {
  try {
    const response = await fetch("/ui-config.json", { cache: "no-store" });
    if (!response.ok) throw new Error("UI configuration endpoint is unavailable.");
    state.config = await response.json();
  } catch {
    state.config = { configured: false, message: "The application configuration could not be loaded." };
  }
  const providerLabels = { Ollama: "Ollama · Local inference", OpenAI: "OpenAI", AzureOpenAI: "Azure OpenAI" };
  $("model-label").textContent = providerLabels[state.config.aiProvider] || "Knowledge assistant";

  if (state.config.authMode === "development" && state.config.configured) {
    setDemoRole(state.config.canSwitchDemoRole && sessionStorage.getItem("assistant-demo-role") === "reviewer" ? "reviewer" : "requester");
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

function setDemoRole(role, view) {
  if (!state.config?.canSwitchDemoRole) role = "requester";
  const reviewer = role === "reviewer";
  state.demoRole = role;
  state.account = { name: reviewer ? "Demo reviewer" : "Demo requester" };
  setSignedIn(state.account);
  $("sign-out-button").classList.add("hidden");
  if (state.config.canSwitchDemoRole) {
    sessionStorage.setItem("assistant-demo-role", role);
    $("identity-chip").classList.add("hidden");
    $("demo-role").classList.remove("hidden");
    $("demo-role").value = role;
  }
  $("switch-to-reviewer").classList.toggle("hidden", reviewer || !state.config.canSwitchDemoRole);
  for (const name of ["workspace", "history"]) document.querySelector(`[data-view="${name}"]`).classList.toggle("hidden", reviewer);
  showView(view || (reviewer ? "reviews" : "workspace"));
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
    showView(state.activeView);
    toast("You are signed in. Your API role determines which actions are available.");
  } catch (error) {
    if (error?.errorCode !== "user_cancelled") showError("Sign-in did not complete. Verify the Entra SPA redirect URI, API scope consent, and role assignment.");
    console.error("Entra sign-in failed", error);
  }
}

async function signOut() {
  state.queryController?.abort();
  state.queryController = null;
  setBusy(false);
  resetActivity();
  state.accessToken = null;
  state.account = null;
  for (const id of ["answer-panel", "history-list", "review-list", "documents-list"]) $(id).replaceChildren();
  for (const id of ["review-count", "document-count", "review-empty", "documents-empty"]) $(id).classList.add("hidden");
  for (const id of ["documents-total", "chunks-total"]) $(id).textContent = "0";
  $("answer-panel").classList.add("hidden");
  $("welcome-panel").classList.remove("hidden");
  $("question-input").value = "";
  $("question-input").dispatchEvent(new Event("input"));
  showView("workspace");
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

async function apiResponse(url, options = {}) {
  const account = state.account;
  const token = await getAccessToken();
  const headers = new Headers(options.headers || {});
  if (token) headers.set("Authorization", `Bearer ${token}`);
  if (state.config?.canSwitchDemoRole && state.demoRole === "reviewer") headers.set("X-Assistant-Demo-Role", "reviewer");
  if (options.body && !(options.body instanceof FormData)) headers.set("Content-Type", "application/json");
  const response = await fetch(url, { ...options, headers, cache: "no-store" });
  if (account !== state.account) throw new Error("The sign-in session changed. Try the request again.");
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
  return response;
}

async function apiFetch(url, options = {}) {
  const response = await apiResponse(url, options);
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

const agentStepLabels = {
  "query-understanding": "Query understanding",
  retrieval: "Evidence retrieval",
  compliance: "Compliance agent",
  risk: "Operational risk agent",
  summarization: "Summarization agent",
  "review-policy": "Human review policy",
  audit: "Audit recording"
};
const agentStatusLabels = {
  Waiting: "Waiting",
  Running: "Running",
  Completed: "Completed",
  NoEvidence: "No evidence",
  Skipped: "Skipped",
  Abstained: "Abstained",
  ReviewRequired: "Review required",
  Recorded: "Recorded",
  TimedOut: "Timed out",
  Incomplete: "Incomplete",
  Stopped: "Stopped",
  Failed: "Failed"
};

const liveStepDescriptions = {
  "query-understanding": "Classify the question and check its potential impact.",
  retrieval: "Search authorized documents for relevant excerpts.",
  compliance: "Check the retrieved evidence for compliance concerns.",
  risk: "Check the same evidence for operational risks.",
  summarization: "Draft an answer and validate its citations.",
  "review-policy": "Apply the rules for independent human review.",
  audit: "Save the answer and its audit event in PostgreSQL."
};

const stepIcons = {
  "query-understanding": "spark",
  retrieval: "search",
  compliance: "shield",
  risk: "chart",
  summarization: "document",
  "review-policy": "flow",
  audit: "book"
};
const stepResultIcons = {
  Completed: "check", Recorded: "check", NoEvidence: "warning", Abstained: "warning",
  ReviewRequired: "warning", TimedOut: "warning", Incomplete: "warning", Failed: "warning"
};
const activityStates = { idle: "Ready", running: "Live", complete: "Finished", saved: "Saved run", stopped: "Stopped", error: "Interrupted" };

function formatDuration(elapsed) {
  if (!Number.isFinite(elapsed)) return "";
  return elapsed === 0 ? "<1 ms" : elapsed < 1000 ? `${elapsed} ms` : `${(elapsed / 1000).toFixed(1)} s`;
}

function renderLiveSteps(steps) {
  $("live-agent-steps").innerHTML = [...steps.values()].map((step) => {
    const status = esc(step.status.toLowerCase());
    const duration = step.status === "Running" ? formatDuration(Math.round(performance.now() - step.started)) : formatDuration(step.elapsedMilliseconds);
    const description = step.sharedModelCall ? "Shared Ollama call" : liveStepDescriptions[step.name];
    return `<li class="live-agent-step ${status}">
      <span class="step-icon">${icon(stepResultIcons[step.status] || stepIcons[step.name] || "flow")}</span>
      <div class="live-step-copy"><strong>${esc(agentStepLabels[step.name] || step.name)}</strong>${description ? `<p>${esc(description)}</p>` : ""}</div>
      ${step.status !== "Waiting" ? `<div class="live-step-result"><span class="agent-status ${status}">${esc(agentStatusLabels[step.status] || step.status)}</span>
        <span class="live-step-time" data-live-step="${esc(step.name)}">${esc(duration || (step.status === "Running" ? "0 s" : ""))}</span></div>` : ""}
    </li>`;
  }).join("");
}

function setActivity(runState, message, steps, elapsed = "") {
  $("agent-progress").dataset.runState = runState;
  $("live-agent-status").textContent = activityStates[runState];
  $("live-agent-message").textContent = message;
  $("live-agent-elapsed").textContent = elapsed;
  const meter = $("live-agent-meter");
  const finished = [...steps.values()].filter((step) => !["Waiting", "Running", "Stopped"].includes(step.status)).length;
  meter.max = steps.size || 1;
  meter.value = finished;
  meter.classList.toggle("hidden", runState === "idle" || steps.size === 0);
  $("stop-query").classList.toggle("hidden", runState !== "running");
  renderLiveSteps(steps);
}

function pendingSteps() {
  return new Map(Object.keys(agentStepLabels).map((name) => [name, { name, status: "Waiting" }]));
}

function resetActivity() {
  setActivity("idle", "The steps below update as agents work.", pendingSteps());
}

async function streamAnswer(question, signal, onStep) {
  const response = await apiResponse("/api/assistant/queries/stream", {
    method: "POST", body: JSON.stringify({ question }), signal
  });
  if (!response.body || !response.headers.get("Content-Type")?.includes("application/x-ndjson")) {
    throw new Error("Live agent updates could not start. Refresh the dashboard and try again.");
  }

  let pending = "";
  for await (const chunk of response.body.pipeThrough(new TextDecoderStream())) {
    pending += chunk;
    let newline;
    while ((newline = pending.indexOf("\n")) !== -1) {
      const line = pending.slice(0, newline);
      pending = pending.slice(newline + 1);
      if (!line.trim()) continue;
      const event = JSON.parse(line);
      if (event.type === "step") onStep(event.step);
      if (event.type === "answer") return event.answer;
      if (event.type === "error") throw new Error(event.message);
    }
  }
  throw new Error("The connection closed before an answer arrived. Check My requests or try again.");
}

function renderAgentActivity(answer, expanded) {
  const run = answer.agentRun;
  if (!Array.isArray(run?.steps) || run.steps.length === 0) return "";

  const retriever = { PostgreSql: "PostgreSQL", AzureAISearch: "Azure AI Search" }[run.retrievalProvider] || run.retrievalProvider;
  const model = { AzureOpenAI: "Azure OpenAI" }[run.modelProvider] || run.modelProvider;
  const evidenceCount = answer.citations?.length || 0;
  const explanations = {
    "query-understanding": `Classified the request as ${formatIntent(answer.intent)}.`,
    retrieval: `${retriever} returned ${evidenceCount} authorized evidence ${evidenceCount === 1 ? "excerpt" : "excerpts"} after filtering.`,
    compliance: answer.complianceAssessment?.summary,
    risk: answer.riskAssessment?.summary,
    summarization: "Produced a cited answer from the retrieved evidence and both assessments.",
    "review-policy": answer.reviewReason,
    audit: "Saved the answer and its audit event in PostgreSQL."
  };
  const renderStep = (step) => {
    const elapsed = step.elapsedMilliseconds;
    const duration = formatDuration(elapsed);
    const note = step.status === "Skipped" ? "Skipped because retrieval returned no authorized evidence."
      : step.status === "Abstained" ? "The model did not produce an answer that met the evidence and citation requirements."
      : step.status === "TimedOut" ? "The shared model call reached its time limit. Retrieved excerpts were kept for review."
      : step.status === "Incomplete" ? "The model returned an incomplete result. Retrieved excerpts were kept for review."
      : explanations[step.name];
    const flags = step.status === "Completed" && (step.name === "compliance" ? answer.complianceAssessment?.flags
      : step.name === "risk" ? answer.riskAssessment?.flags : null);
    return `<div class="agent-step">
      <div class="agent-step-heading"><strong>${esc(agentStepLabels[step.name] || step.name)}</strong><span>${esc(duration)}</span></div>
      <span class="agent-status ${esc(step.status.toLowerCase())}">${esc(agentStatusLabels[step.status] || step.status)}</span>
      ${note ? `<p>${esc(note)}</p>` : ""}
      ${flags?.length ? `<div class="flag-row">${flags.map((flag) => `<span class="flag-chip">${esc(flag)}</span>`).join("")}</div>` : ""}
    </div>`;
  };

  const sharedCall = run.steps.some((step) => step.sharedModelCall);
  const groupedNames = sharedCall ? ["compliance", "risk", "summarization"] : ["compliance", "risk"];
  const assessments = run.steps.filter((step) => groupedNames.includes(step.name));
  const phases = run.steps.filter((step) => step.name === "compliance" || !groupedNames.includes(step.name)).map((step) => {
    if (step.name !== "compliance") return `<li>${renderStep(step)}</li>`;
    const concurrent = assessments.length === 2 && assessments.every((assessment) => assessment.status === "Completed");
    const label = sharedCall ? "Evidence analysis · Shared Ollama call" : `Evidence assessments${concurrent ? " · Dispatched concurrently" : ""}`;
    return `<li class="agent-phase"><div class="agent-phase-heading">${esc(label)}</div>
      <div class="agent-branch">${assessments.map(renderStep).join("")}</div></li>`;
  });
  return `<details class="agent-activity"${expanded ? " open" : ""}>
    <summary><strong>Agent activity</strong><span>${esc(model)} · ${run.steps.length} steps</span></summary>
    <ol class="agent-steps">${phases.join("")}</ol>
  </details>`;
}

function safeSourceLink(source) {
  try {
    const url = new URL(source);
    if (url.origin === "https://www.ecfr.gov") {
      url.pathname = url.pathname.replace(/^\/current\/title-12\/part\/(\d+)$/, "/current/title-12/part-$1");
    }
    return url.protocol === "https:" ? url.href : null;
  } catch { return null; }
}

function renderCitations(citations, linkFromAnswer = false) {
  if (!Array.isArray(citations) || citations.length === 0) return "";
  return `<section class="citation-list"><h3>Source evidence <span>${citations.length}</span></h3>${citations.map((citation) => {
    const href = safeSourceLink(citation.source);
    const title = esc(citation.title || citation.documentId || "Untitled source");
    const titleMarkup = href ? `<a class="citation-source" href="${esc(href)}" target="_blank" rel="noopener noreferrer">${title}${icon("diagonal")}</a>` : title;
    const version = citation.sourceVersion ? `<span title="${esc(citation.sourceVersion)}">Version ${esc(citation.sourceVersion.slice(0, 12))}</span>` : "";
    const excerpt = citation.excerpt ? `<details class="citation-excerpt"><summary>View indexed excerpt</summary><blockquote>${esc(citation.excerpt)}</blockquote>${version}</details>` : version;
    const anchor = linkFromAnswer ? ` id="source-${esc(citation.reference)}" tabindex="-1"` : "";
    return `<article class="citation-item"${anchor}><span class="citation-ref">${esc(citation.reference)}</span><div class="citation-copy"><strong>${titleMarkup}</strong>${citation.section ? `<small>${esc(citation.section)}</small>` : ""}${excerpt}</div></article>`;
  }).join("")}</section>`;
}

function renderStatus(status) {
  return `<span class="review-status ${esc((status || "").toLowerCase())}">${esc(statusLabels[status] || "Status unavailable")}</span>`;
}

function renderAnswer(answer, fromHistory = false) {
  $("welcome-panel").classList.add("hidden");
  const topics = Array.isArray(answer.topics) ? answer.topics : [];
  const percentage = Math.max(0, Math.min(100, Math.round((Number(answer.confidenceScore) || 0) * 100)));
  const intent = esc(formatIntent(answer.intent));
  const references = new Set((answer.citations || []).map((citation) => citation.reference));
  const content = esc(answer.answer || "The assistant returned no answer.").replace(/\[(C[1-9]\d*)\]/g, (match, key) => references.has(key)
    ? `<a class="citation-mark" href="#source-${key}" aria-label="View source ${key}">${match}</a>` : match);
  const topicMarkup = topics.length ? `<div class="topic-row">${topics.map((topic) => `<span class="topic-chip">${esc(topic)}</span>`).join("")}</div>` : "";
  $("answer-panel").innerHTML = `
    <div class="answer-head"><span class="feature-icon"><svg aria-hidden="true"><use href="#icon-spark"/></svg></span><div><h2 class="answer-title">Answer</h2><p class="answer-meta"><span>${intent}</span> · <time datetime="${esc(answer.createdAt)}">${esc(formatDate(answer.createdAt))}</time></p></div>${renderStatus(answer.status)}</div>
    ${fromHistory ? '<button type="button" class="text-button answer-back" data-back-to-history>← Back to my requests</button>' : ""}
    ${topicMarkup}
    <div class="answer-content">${content}</div>
    <p class="answer-advisory">Advisory only. Verify critical guidance with the source owner.</p>
    ${answer.requiresHumanReview ? `<div class="review-reason"><strong>Why review was requested</strong><p>${esc(answer.reviewReason)}</p>${answer.status === "Pending" ? '<p>Wait for an independent decision before acting on this draft.</p>' : ""}</div>` : ""}
    ${answer.reviewedAt ? `<div class="review-decision"><strong>Reviewer decision</strong><time datetime="${esc(answer.reviewedAt)}">${esc(formatDate(answer.reviewedAt))}</time>${answer.reviewRationale ? `<p>${esc(answer.reviewRationale)}</p>` : ""}</div>` : ""}
    <div class="confidence-row"><span class="confidence-label">Evidence score</span><meter min="0" max="100" value="${percentage}" aria-label="Evidence score"></meter><strong>${percentage}%</strong></div>
    <p class="confidence-method">${esc(answer.confidenceMethod || "Evidence score is a heuristic, not a probability.")}</p>
    ${renderCitations(answer.citations, true)}
    ${renderAgentActivity(answer, false) || `<div class="answer-bottom">${renderAssessments(answer)}</div>`}
  `;
  $("answer-panel").classList.remove("hidden");
  if (state.activeView === "workspace") $("answer-panel").scrollIntoView({ block: "nearest" });
}

async function askQuestion() {
  if (state.busy) return;
  hideError();
  const question = $("question-input").value.trim();
  if (question.length < 5) {
    showError("Add a little more detail so the assistant can search for the right evidence.");
    return;
  }
  const controller = new AbortController();
  state.queryController = controller;
  const started = performance.now();
  const steps = pendingSteps();
  const elapsed = () => formatDuration(Math.round(performance.now() - started));
  $("answer-panel").classList.add("hidden");
  $("welcome-panel").classList.add("hidden");
  setActivity("running", "Connecting to the assistant…", steps, "0 s");
  if (window.matchMedia("(max-width: 890px)").matches) $("agent-progress").scrollIntoView({ block: "start" });
  const clock = window.setInterval(() => {
    const now = performance.now();
    $("live-agent-elapsed").textContent = elapsed();
    $("live-agent-steps").querySelectorAll("[data-live-step]").forEach((element) => {
      const step = steps.get(element.dataset.liveStep);
      if (step?.status === "Running") element.textContent = formatDuration(Math.round(now - step.started));
    });
  }, 1000);
  setBusy(true);
  try {
    const answer = await streamAnswer(question, controller.signal, (step) => {
      if (!steps.has(step?.name)) return;
      steps.set(step.name, { ...step, started: performance.now() });
      const active = [...steps.values()].filter((item) => item.status === "Running");
      const activity = active.length > 1 && active.every((item) => item.sharedModelCall)
        ? "Ollama is analyzing the evidence in one shared model call."
        : active.length > 1 ? active.map((item) => agentStepLabels[item.name]).join(" and ") + " are running."
        : active.length === 1 ? liveStepDescriptions[active[0].name]
        : `${agentStepLabels[step.name]} · ${agentStatusLabels[step.status] || step.status}`;
      setActivity("running", activity, steps, elapsed());
    });
    if (state.queryController !== controller) return;
    const savedSteps = answer.agentRun?.steps;
    savedSteps?.forEach((step) => steps.set(step.name, {
      ...step,
      elapsedMilliseconds: step.elapsedMilliseconds ?? steps.get(step.name)?.elapsedMilliseconds
    }));
    const outcome = steps.get("summarization")?.status;
    const message = outcome === "TimedOut" ? "Model timed out. Retrieved excerpts are available."
      : outcome === "Incomplete" ? "Model output was incomplete. Retrieved excerpts are available."
      : outcome === "Skipped" ? "The search returned no authorized evidence."
      : outcome === "Abstained" ? "The retrieved evidence was insufficient for an answer."
      : "Answer and evidence are available.";
    setActivity("complete", message, steps, elapsed());
    renderAnswer(answer);
    if (state.config.authMode !== "development") setConnection("API ready");
  } catch (error) {
    if (state.queryController !== controller) return;
    const canceled = error.name === "AbortError";
    const message = canceled ? "Run stopped. You can ask another question." : error.message || "The request could not be completed.";
    for (const step of steps.values()) {
      if (step.status === "Running") step.status = canceled ? "Stopped" : "Failed";
    }
    setActivity(canceled ? "stopped" : "error", message, steps, elapsed());
    $("welcome-panel").classList.remove("hidden");
    if (error.message?.includes("signed in")) setConnection("Sign in to connect", "error");
  } finally {
    window.clearInterval(clock);
    if (state.queryController === controller) {
      state.queryController = null;
      setBusy(false);
    }
  }
}

function renderReviewCard(answer) {
  const title = formatIntent(answer.intent);
  const content = esc(answer.answer || "No answer body was returned.");
  return `<article class="review-card" data-query-id="${esc(answer.queryId)}">
    <div class="review-card-top"><h2>${esc(title)}</h2><time datetime="${esc(answer.createdAt)}">${esc(formatDate(answer.createdAt))}</time></div>
    <div class="review-reason">${esc(answer.reviewReason || "Review requested by the workflow.")}</div>
    <div class="review-answer">${content}</div>
    ${renderAgentActivity(answer, false) || `<div class="answer-bottom">${renderAssessments(answer)}</div>`}
    ${renderCitations(answer.citations)}
    <div class="review-actions"><label>Decision rationale <span>(optional)</span><textarea maxlength="1000" rows="2" data-rationale placeholder="What supports your decision?"></textarea></label><div class="review-buttons"><button class="button button-outline" type="button" data-review="false">Reject</button><button class="button button-approve" type="button" data-review="true">Approve answer</button></div></div>
  </article>`;
}

function renderDocument(document) {
  const source = safeSourceLink(document.sourceUri);
  const title = esc(document.title || "Untitled source");
  const sourceMarkup = source ? `<a href="${esc(source)}" target="_blank" rel="noopener noreferrer">Open source${icon("diagonal")}</a>` : esc(document.sourceUri || "Uploaded file");
  return `<article class="document-row" data-document-id="${esc(document.id)}">
    <span class="feature-icon">${icon("document")}</span>
    <div class="document-main"><strong>${title}</strong><span>${sourceMarkup}</span><small>SHA-256 ${esc(document.checksum)} · Updated ${esc(new Date(document.updatedAt).toLocaleString())}</small></div>
    <span class="document-chunks">${Number(document.chunkCount) || 0} chunks</span>
    <button class="button button-outline document-delete" type="button" data-delete-document>Remove</button>
  </article>`;
}

async function loadDocuments() {
  $("documents-list").innerHTML = '<div class="loading-state">Loading tenant sources…</div>';
  $("documents-empty").classList.add("hidden");
  try {
    const documents = await apiFetch("/api/documents");
    const items = Array.isArray(documents) ? documents : [];
    $("document-count").textContent = String(items.length);
    $("document-count").classList.toggle("hidden", items.length === 0);
    $("documents-total").textContent = String(items.length);
    $("chunks-total").textContent = String(items.reduce((total, item) => total + (Number(item.chunkCount) || 0), 0));
    $("documents-list").innerHTML = items.map(renderDocument).join("");
    $("documents-empty").classList.toggle("hidden", items.length !== 0);
  } catch (error) {
    $("documents-list").innerHTML = "";
    showError(error.message || "Could not load the document index.");
  }
}

async function indexDocuments() {
  const input = $("document-files");
  if (!input.files.length) {
    toast("Choose one or more files to index.", true);
    return;
  }
  const button = $("index-documents-button");
  button.disabled = true;
  button.textContent = "Indexing…";
  try {
    const form = new FormData();
    for (const file of input.files) form.append("files", file, file.name);
    const result = await apiFetch("/api/documents", { method: "POST", body: form });
    toast(`Indexed ${result.indexedCount} source${result.indexedCount === 1 ? "" : "s"}.`);
    input.value = "";
    $("document-file-label").textContent = "No files selected";
    await loadDocuments();
  } catch (error) {
    toast(error.message || "The selected sources could not be indexed.", true);
  } finally {
    button.disabled = false;
    button.textContent = "Index selected";
  }
}

async function reindexDocuments() {
  const button = $("reindex-documents-button");
  button.disabled = true;
  button.textContent = "Reindexing…";
  try {
    const result = await apiFetch("/api/documents/reindex", { method: "POST" });
    toast(`Reindexed ${result.indexedCount} source${result.indexedCount === 1 ? "" : "s"}.`);
    await loadDocuments();
  } catch (error) {
    toast(error.message || "The sources could not be reindexed.", true);
  } finally {
    button.disabled = false;
    button.textContent = "Reindex all sources";
  }
}

async function removeDocument(documentId, button) {
  if (!window.confirm("Remove this source and all of its indexed chunks and vectors?")) return;
  button.disabled = true;
  try {
    await apiFetch(`/api/documents/${encodeURIComponent(documentId)}`, { method: "DELETE" });
    toast("Source and its indexed vectors were removed.");
    await loadDocuments();
  } catch (error) {
    toast(error.message || "The source could not be removed.", true);
    button.disabled = false;
  }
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

async function submitReview(card, approve) {
  const queryId = card.dataset.queryId;
  const rationale = card.querySelector("[data-rationale]").value.trim();
  const buttons = card.querySelectorAll("[data-review]");
  buttons.forEach((button) => { button.disabled = true; });
  try {
    await apiFetch(`/api/assistant/queries/${encodeURIComponent(queryId)}/review`, {
      method: "POST",
      body: JSON.stringify({ approve, rationale: rationale || null })
    });
    toast(approve ? "Answer approved and audit event recorded." : "Answer rejected and audit event recorded.");
    await loadReviews();
  } catch (error) {
    toast(error.message || "The review could not be recorded.", true);
    buttons.forEach((button) => { button.disabled = false; });
  }
}

async function loadHistory() {
  const list = $("history-list");
  $("history-empty").classList.add("hidden");
  if (!state.account) {
    list.replaceChildren();
    $("history-empty").classList.remove("hidden");
    return;
  }
  list.innerHTML = '<div class="loading-state">Loading your requests…</div>';
  try {
    const requests = await apiFetch("/api/assistant/queries");
    list.innerHTML = requests.map((request) => `<button class="history-row" type="button" data-open-request="${esc(request.queryId)}"><span><strong>${esc(formatIntent(request.intent))}</strong><time datetime="${esc(request.createdAt)}">${esc(formatDate(request.createdAt))}</time></span>${renderStatus(request.status)}<span class="row-arrow" aria-hidden="true">›</span></button>`).join("");
    $("history-empty").classList.toggle("hidden", requests.length > 0);
  } catch (error) {
    list.replaceChildren();
    if (state.activeView === "history") showError(error.message || "Could not load your requests.");
  }
}

async function openRequest(button) {
  if (state.busy) {
    toast("Finish or stop the current run before opening a saved answer.");
    return;
  }
  button.disabled = true;
  try {
    const answer = await apiFetch(`/api/assistant/queries/${encodeURIComponent(button.dataset.openRequest)}`);
    if (state.activeView !== "history" || state.busy) return;
    const steps = new Map((answer.agentRun?.steps || []).map((step) => [step.name, step]));
    showView("workspace");
    setActivity("saved", steps.size ? "Recorded workflow for this answer." : "This answer has no saved agent activity.", steps);
    renderAnswer(answer, true);
  } catch (error) {
    showError(error.message || "Could not open this request.");
  } finally {
    button.disabled = false;
  }
}

$("sign-in-button").addEventListener("click", signIn);
$("sign-out-button").addEventListener("click", signOut);
$("ask-button").addEventListener("click", askQuestion);
$("demo-role").addEventListener("change", (event) => setDemoRole(event.target.value, event.target.value === "requester" ? "history" : "reviews"));
$("switch-to-reviewer").addEventListener("click", () => setDemoRole("reviewer", "reviews"));
$("stop-query").addEventListener("click", () => state.queryController?.abort());
$("question-input").addEventListener("input", (event) => {
  $("question-length").textContent = `${event.target.value.length} / 4000`;
});
$("question-input").addEventListener("keydown", (event) => {
  if (event.key === "Enter" && !event.shiftKey && !event.isComposing) {
    event.preventDefault();
    askQuestion();
  }
});
document.querySelectorAll(".prompt-link").forEach((button) => button.addEventListener("click", () => {
  showView("workspace");
  $("question-input").value = button.dataset.prompt || "";
  $("question-input").dispatchEvent(new Event("input"));
  $("question-input").focus();
}));
$("home-link").addEventListener("click", (event) => {
  event.preventDefault();
  showView("workspace");
  window.scrollTo(0, 0);
});
$("history-refresh").addEventListener("click", loadHistory);
$("review-refresh").addEventListener("click", () => state.account ? loadReviews() : showError("Sign in as a reviewer to open the queue."));
$("history-list").addEventListener("click", (event) => {
  const button = event.target.closest("[data-open-request]");
  if (button) openRequest(button);
});
$("answer-panel").addEventListener("click", (event) => {
  if (event.target.closest("[data-back-to-history]")) showView("history");
});
document.querySelectorAll(".nav-item").forEach((button) => button.addEventListener("click", () => showView(button.dataset.view)));
$("document-files").addEventListener("change", (event) => {
  const files = Array.from(event.target.files || []);
  $("document-file-label").textContent = files.length ? `${files.length} file${files.length === 1 ? "" : "s"} selected` : "No files selected";
});
$("index-documents-button").addEventListener("click", indexDocuments);
$("reindex-documents-button").addEventListener("click", reindexDocuments);
$("documents-list").addEventListener("click", (event) => {
  const button = event.target.closest("button[data-delete-document]");
  const row = button?.closest("[data-document-id]");
  if (button && row) removeDocument(row.dataset.documentId, button);
});
$("review-list").addEventListener("click", (event) => {
  const button = event.target.closest("button[data-review]");
  if (!button) return;
  const card = button.closest("[data-query-id]");
  if (card) submitReview(card, button.dataset.review === "true");
});
resetActivity();
loadConfig();
