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

form.addEventListener('submit', async event => {
	event.preventDefault();
	problem.textContent = '';
	// Copied with a line end or in quotes.
	const key = field.value.trim().replace(/[^\x21-\x7e]/g, '');
	try {
		const app = await ask('', key);
		const description = await ask('/openapi.json', key);
		const ui = SwaggerUIBundle({
			spec: description,
			domNode: document.getElementById('api'),
			// Without this, it would send the description to a website to check it.
			validatorUrl: null,
			docExpansion: 'list',
			defaultModelsExpandDepth: 0,
			onComplete: () => ui.preauthorizeApiKey('key', key),
		});
		field.value = '';
		form.hidden = true;
		who.textContent = `You use the key of ${app.app}, which may ${app.changesAllowed ? 'use the deck and change keys' : 'use the deck, but not change keys'}.`;
		who.hidden = false;
	} catch (error) {
		problem.textContent = error instanceof TypeError ? 'DeckHost doesn\'t answer. Is it open, with the local API on?' : error.message;
	}
});
