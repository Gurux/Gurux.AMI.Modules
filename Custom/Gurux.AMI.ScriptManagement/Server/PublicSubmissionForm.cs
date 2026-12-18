// --------------------------------------------------------------------------
// Gurux Ltd
//
// Copyright (c) Gurux Ltd.
//
// This file is part of Gurux Device Framework.
//
// Commit: $Format:%H$
// Date:   $Format:%cI$
//
// This software is available under either of the following licenses:
//
// 1. GNU General Public License, version 2 only (GPL-2.0-only).
//    See the LICENSE file included with this distribution.
//
// 2. A commercial license granted by Gurux Ltd under a separate written
//    agreement. Use under this option requires a valid commercial license
//    and is governed by the terms of that agreement.
//
// If you have not obtained a commercial license from Gurux Ltd,
// use of this software is governed by GPL-2.0-only.
//
// Commercial licensing: https://www.gurux.fi/
//
// SPDX-License-Identifier: GPL-2.0-only OR LicenseRef-Gurux-Commercial
// --------------------------------------------------------------------------

namespace Gurux.AMI.ScriptManagement.Server;

internal static class PublicSubmissionForm
{
    internal const string Html = """
<!doctype html>
<html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>Submit an AMI script</title>
<style>body{font:16px system-ui;margin:2rem auto;padding:0 1rem;max-width:850px}label{display:block;margin-top:1rem}input,textarea,select{box-sizing:border-box;width:100%;padding:.5rem}textarea{font-family:monospace}button{margin-top:1rem;padding:.6rem 1rem}#result{white-space:pre-wrap}</style>
</head><body><h1>Submit an AMI script</h1>
<p>Anyone can submit C# source. An administrator reviews every submission before it is published in the Gurux AMI catalog. Submitted code is never run by this service.</p>
<form id="submission">
<label>New script or update<select id="existing"><option value="">New script</option></select></label>
<label>Script identifier<input name="scriptId" required maxlength="200" placeholder="Gurux.AMI.Example"></label>
<label>Published version being updated<input name="baseVersion" readonly placeholder="New script"></label>
<label>Source filename (.cs or .csx)<input name="fileName" required maxlength="200" placeholder="Example.cs"></label>
<label>Description<textarea name="description" required maxlength="4000" rows="3"></textarea></label>
<label>Author<input name="author" required maxlength="4000"></label>
<label>License<input name="license" required maxlength="4000" value="CC0-1.0"></label>
<label>AMI version range<input name="amiVersionRange" required maxlength="4000" value="[4.1.0,5.0.0)"></label>
<label>C# source (maximum 64 KiB)<textarea name="source" required maxlength="65536" rows="18"></textarea></label>
<button type="submit">Submit for review</button></form><p id="result" role="status"></p>
<script nonce="__NONCE__">
const form = document.getElementById('submission');
const result = document.getElementById('result');
const selection = document.getElementById('existing');
let catalog = [];
const moduleBase = new URL(location.href); moduleBase.pathname = moduleBase.pathname.replace(/\/submit\/?$/, '/'); moduleBase.search = ''; moduleBase.hash = '';
fetch(new URL('catalog', moduleBase), {credentials:'omit'}).then(async response => {
  if (!response.ok) { throw new Error('Published scripts could not be loaded.'); }
  catalog = await response.json();
  for (const script of catalog) {
    const option = document.createElement('option'); option.value = script.id; option.textContent = script.id + ' (' + script.version + ')'; selection.append(option);
  }
}).catch(() => { result.textContent = 'The catalog is unavailable. Refresh before submitting an update.'; });
selection.addEventListener('change', () => {
  const script = catalog.find(item => item.id === selection.value);
  form.elements.scriptId.value = script ? script.id : ''; form.elements.scriptId.readOnly = !!script;
  form.elements.baseVersion.value = script ? script.version : '';
  for (const key of ['fileName','description','author','license','amiVersionRange']) {
    form.elements[key].value = script ? script[key] : (key === 'license' ? 'CC0-1.0' : key === 'amiVersionRange' ? '[4.1.0,5.0.0)' : '');
  }
});
form.addEventListener('submit', async event => {
  event.preventDefault(); const button = form.querySelector('button'); button.disabled = true; result.textContent = 'Submitting...';
  try {
    const data = Object.fromEntries(new FormData(form)); if (!data.baseVersion) { data.baseVersion = null; }
    if (new TextEncoder().encode(data.source).length > 65536) { throw new Error('Source exceeds 64 KiB.'); }
    const response = await fetch(new URL('submissions', moduleBase), {method:'POST', credentials:'omit', headers:{'Content-Type':'application/json'}, body:JSON.stringify(data)});
    const body = await response.json();
    if (!response.ok) { throw new Error(body.detail || 'Submission failed.'); }
    result.textContent = 'Submitted for administrator review. Receipt: ' + body.id;
  } catch(error) { result.textContent = error.message || 'Submission failed. Please retry.'; }
  finally { button.disabled = false; }
});
</script></body></html>
""";
}
