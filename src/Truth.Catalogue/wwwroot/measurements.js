const target = document.querySelector("#target");
const message = document.querySelector("#message");
const article = document.querySelector("#card");
const number = new Intl.NumberFormat(undefined, { maximumSignificantDigits: 4 });

function element(tag, value) {
    const node = document.createElement(tag);
    if (value !== undefined) node.textContent = value;
    return node;
}

function render(index) {
    const selected = index.targets.find(item => item.id === target.value);
    const card = selected?.card;
    message.hidden = Boolean(card);
    article.hidden = !card;
    if (!card) {
        message.textContent = "No next-measurement comparison has been registered for this target.";
        return;
    }

    document.querySelector("#status").textContent = card.status === "unresolved"
        ? "Unresolved" : "Conditional recommendation";
    document.querySelector("#question").textContent = card.question;
    document.querySelector("#scope").textContent = card.scope;
    document.querySelector("#explanations").replaceChildren(
        ...card.explanations.map(explanation => element("li", explanation)));

    const options = card.options.map(option => {
        const panel = element("div");
        panel.className = "option";
        const label = option.id === card.preferredOptionId ? option.label + " (preferred)" : option.label;
        panel.append(element("h4", label), element("p", number.format(option.cost) + " " + option.costUnit),
            element("p", option.summary));
        if (option.metrics.length) {
            const metrics = element("dl");
            for (const metric of option.metrics) {
                const bounds = metric.lower === null ? "" :
                    " [" + number.format(metric.lower) + ", " + number.format(metric.upper) + "]";
                metrics.append(element("dt", metric.label),
                    element("dd", number.format(metric.estimate) + bounds + " " + metric.unit));
            }
            panel.append(metrics);
        }
        return panel;
    });
    document.querySelector("#options").replaceChildren(...options);
    renderScenarios(card);
    document.querySelector("#decision").textContent = card.decision;
    document.querySelector("#references").replaceChildren(...card.references.map(reference => {
        const row = element("li");
        const link = element("a", reference.label);
        if (new URL(reference.url).protocol === "https:") link.href = reference.url;
        row.append(link, document.createTextNode(" (" + reference.evidence + ")"));
        return row;
    }));
}

function renderScenarios(card) {
    const panel = document.querySelector("#scenario-panel");
    const comparison = card.scenarios;
    panel.hidden = !comparison;
    panel.open = false;
    if (!comparison) return;

    const table = element("table");
    table.append(element("caption", comparison.label + " (" + comparison.unit + ")"));
    const header = element("tr");
    for (const label of ["Scenario", ...card.options.map(option => option.label)]) {
        const cell = element("th", label);
        cell.scope = "col";
        header.append(cell);
    }
    const head = element("thead");
    head.append(header);
    table.append(head);
    const body = element("tbody");
    for (const data of comparison.rows) {
        const row = element("tr");
        const label = element("th", data.label);
        label.scope = "row";
        row.append(label);
        for (const option of card.options)
            row.append(element("td", number.format(data.byOption[option.id])));
        body.append(row);
    }
    table.append(body);
    document.querySelector("#scenarios").replaceChildren(table);
}

async function load() {
    const response = await fetch("/api/measurements");
    if (!response.ok) throw new Error("HTTP " + response.status);
    const index = await response.json();
    document.querySelector("#revision").textContent = index.contentSha256
        ? "Catalogue revision " + index.revision + " · comparisons SHA-256 " + index.contentSha256.slice(0, 12)
        : "Catalogue revision " + index.revision + " · no comparisons loaded";
    for (const item of index.targets) {
        const option = element("option", item.card ? item.name + " · comparison available" : item.name);
        option.value = item.id;
        target.append(option);
    }
    const requested = new URLSearchParams(location.search).get("id");
    if (index.targets.some(item => item.id === requested)) {
        target.value = requested;
    } else {
        const firstCard = index.targets.find(item => item.card);
        if (firstCard) target.value = firstCard.id;
    }
    target.disabled = false;
    target.addEventListener("change", () => render(index));
    render(index);
}

load().catch(error => {
    message.textContent = "Unable to load measurement comparisons (" + error.message + ").";
});
