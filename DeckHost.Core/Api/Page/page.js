'use strict';

const form = document.getElementById('open');
const field = document.getElementById('key');
const problem = document.getElementById('problem');
const who = document.getElementById('who');

async function ask(path, key) {
	const answer = await fetch('/api/v1' + path, { headers: { Authorization: 'Bearer ' + key } });
	if (answer.status === 401) {
		throw new Error('No app in DeckHost has this key. Copy it again from DeckHost settings → Local API and AI.');
	}
	const body = await answer.json();
	if (!answer.ok) {
		throw new Error(body.error);
	}
	return body;
}

const picker = document.getElementById('picker');
const lists = Object.fromEntries(['device', 'layout', 'control', 'variable'].map(name => [name, document.getElementById(name)]));
const testRequest = '/layouts/{layout}/controls/{control}/test';

let ui;
let spec;
let appKey;
let devices = [];
let layouts = [];
let assignments = [];
let variables = [];

// What was filled in last, so that a new look at the deck doesn't overwrite what someone typed.
const filled = {};

function choose(list, options, wanted) {
	list.replaceChildren(...options.map(([value, text]) => new Option(text, value)));
	list.value = options.some(([value]) => value === wanted) ? wanted : options[0]?.[0] ?? '';
	list.disabled = options.length === 0;
}

function layoutName(layout) {
	const parent = layouts.find(other => other.id === layout.parent);
	return (parent ? layoutName(parent) + ' › ' : '') + layout.name;
}

function controlName(control) {
	const does = assignments.find(assignment => assignment.control === control.id);
	return `${control.name}: ${does ? does.text || does.actionName : 'empty'}`;
}

// A variable of one control has the same name as another's.
const variableId = variable => JSON.stringify([variable.name, variable.scope, variable.layout, variable.device, variable.control]);

function eachRequest(use) {
	for (const [path, methods] of Object.entries(spec.paths)) {
		for (const [method, request] of Object.entries(methods)) {
			use(path, method, request);
		}
	}
}

function fillParameters(isMine, values) {
	eachRequest((path, method, request) => {
		for (const parameter of request.parameters ?? []) {
			if (parameter.name in values && isMine(path, parameter)) {
				ui.specActions.changeParam([path, method], parameter.name, parameter.in, values[parameter.name] ?? '', false);
			}
		}
	});
}

function fillBody(path, method, change) {
	const content = spec.paths[path]?.[method]?.requestBody?.content['application/json'];
	const written = ui.oas3Selectors.requestBodyValue(path, method);
	let body;
	try {
		body = typeof written === 'string' ? JSON.parse(written) : { ...content.example };
	} catch {
		// Someone is writing in it.
		return;
	}
	change(body);
	// Else opening the request for the first time puts the example back.
	ui.oas3Actions.setRetainRequestBodyValueFlag({ value: true, pathMethod: [path, method] });
	ui.oas3Actions.setRequestBodyValue({ value: JSON.stringify(body, null, 2), pathMethod: [path, method] });
}

function fill() {
	for (const name of ['device', 'layout', 'control']) {
		const value = lists[name].value;
		if (filled[name] === value) {
			continue;
		}
		filled[name] = value;
		fillParameters((path, parameter) => parameter.in === 'path', { [name]: value });
		if (name === 'device') {
			fillBody('/layouts', 'post', body => { body.device = value; });
		} else if (name === 'layout') {
			fillBody('/devices/{device}/show', 'post', body => { body.layout = value; });
		} else {
			const inputs = devices.find(device => device.id === lists.device.value)?.controls.find(control => control.id === value)?.inputs ?? [];
			for (const path of [testRequest, '/devices/{device}/controls/{control}/input']) {
				fillBody(path, 'post', body => { body.input = inputs.includes(body.input) ? body.input : inputs[0] ?? body.input; });
			}
		}
	}
	const variable = lists.variable.value;
	if (filled.variable !== variable) {
		filled.variable = variable;
		const [name, scope, layout, device, control] = variable ? JSON.parse(variable) : [];
		fillParameters(path => path.startsWith('/variables/'), { name, scope, layout, device, control });
	}
}

// Every list depends on the one before it.
async function showChoices(wanted) {
	choose(lists.device, devices.map(device => [device.id, device.name + (device.connected ? '' : ' (not connected)')]), wanted.device ?? devices.find(device => device.connected)?.id);
	const here = layouts.filter(layout => layout.device === lists.device.value);
	choose(lists.layout, here.map(layout => [layout.id, layoutName(layout) + (layout.shown ? ' (shown now)' : '')]), wanted.layout ?? here.find(layout => layout.shown)?.id);
	const layout = lists.layout.value;
	const found = layout ? (await ask('/layouts/' + encodeURIComponent(layout), appKey)).controls ?? [] : [];
	if (layout !== lists.layout.value) {
		// Something else was picked meanwhile, and that shows its own.
		return;
	}
	assignments = found;
	const controls = devices.find(device => device.id === lists.device.value)?.controls ?? [];
	choose(lists.control, controls.map(control => [control.id, controlName(control)]), wanted.control ?? controls.find(control => assignments.some(assignment => assignment.control === control.id))?.id);
	choose(lists.variable, [['', 'None, or a new one'], ...variables.map(variable => [variableId(variable), variable.name + (variable.scope === 'global' ? '' : ` (${variable.scope})`)])], wanted.variable);
	fill();
}

const picked = () => Object.fromEntries(Object.entries(lists).map(([name, list]) => [name, list.value]));

async function lookAgain() {
	let all;
	[devices, layouts, all] = await Promise.all(['/devices', '/layouts', '/variables'].map(path => ask(path, appKey)));
	variables = all.filter(variable => variable.canChange);
	await showChoices(ui && filled.device !== undefined ? picked() : {});
}

function quietly(work) {
	work.catch(error => { document.getElementById('picked').textContent = error instanceof TypeError ? 'DeckHost doesn\'t answer. Is it open, with the local API on?' : error.message; });
}

lists.device.addEventListener('change', () => quietly(showChoices({ device: lists.device.value, variable: lists.variable.value })));
lists.layout.addEventListener('change', () => quietly(showChoices(picked())));
lists.control.addEventListener('change', fill);
lists.variable.addEventListener('change', fill);
picker.addEventListener('submit', event => event.preventDefault());
// The deck may have been changed in DeckHost itself.
window.addEventListener('focus', () => {
	if (!picker.hidden) {
		quietly(lookAgain());
	}
});

document.getElementById('test').addEventListener('click', () => {
	const { tags: [tag], operationId } = spec.paths[testRequest].post;
	ui.layoutActions.show(['operations-tag', tag], true);
	ui.layoutActions.show(['operations', tag, operationId], true);
	// Drawn after this.
	setTimeout(() => document.querySelector(`[id$="${operationId}"]`)?.scrollIntoView({ behavior: 'smooth' }), 100);
});

form.addEventListener('submit', async event => {
	event.preventDefault();
	problem.textContent = '';
	// Copied with a line end or in quotes.
	const key = field.value.trim().replace(/[^\x21-\x7e]/g, '');
	try {
		const app = await ask('', key);
		spec = await ask('/openapi.json', key);
		appKey = key;
		ui = SwaggerUIBundle({
			spec,
			domNode: document.getElementById('api'),
			// Without this, it would send the description to a website to check it.
			validatorUrl: null,
			docExpansion: 'list',
			defaultModelsExpandDepth: 0,
			tryItOutEnabled: true,
			onComplete: () => {
				ui.preauthorizeApiKey('key', key);
				quietly(lookAgain().then(() => { picker.hidden = false; }));
			},
			responseInterceptor: answer => {
				// Something may have a new name, or be gone.
				if (answer.ok && !picker.hidden) {
					quietly(lookAgain());
				}
				return answer;
			},
		});
		field.value = '';
		form.hidden = true;
		document.getElementById('test').hidden = false;
		document.getElementById('test-name').hidden = true;
		who.textContent = `You use the key of ${app.app}, which may ${app.changesAllowed ? 'use the deck and change keys' : 'use the deck, but not change keys'}.`;
		who.hidden = false;
	} catch (error) {
		problem.textContent = error instanceof TypeError ? 'DeckHost doesn\'t answer. Is it open, with the local API on?' : error.message;
	}
});
