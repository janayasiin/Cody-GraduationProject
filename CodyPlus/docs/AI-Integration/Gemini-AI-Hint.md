# Gemini AI hints

`POST /api/coding-challenges/activities/{activityId}/hint` requires a UUID `requestId` and the student's current source code, including incomplete code. The frontend creates one UUID per hint action and reuses it only when retrying that same action. The backend stores each successfully generated hint and permits at most three per authenticated user and Coding Challenge Activity. Repeating a completed `requestId` returns its stored hint without another Gemini call. `GET /api/coding-challenges/activities/{activityId}/hints` returns the caller's saved hints and remaining quota.

The BLL loads the challenge topic and statement from SQL Server, then sends only those fields and the current code to Google's Gemini `generateContent` REST API. It does not pass test cases, hidden inputs, expected outputs, student identity, access tokens, or database details. A Gemini failure releases the pending reservation and does not count against the three successful hints.

The prompt asks Gemini to give one brief, age-appropriate Arabic learning hint and not a complete solution. Output tokens and characters are capped. Common code fences and C++ solution markers trigger a generic fallback hint. Because Gemini is generative, prompt instructions and output heuristics cannot guarantee that every possible complete solution is caught; review this behavior with the frontend and course team before exposing it to students.

Configure `CodingChallenges:Gemini:ApiKey` using .NET User Secrets locally or a deployment secret in hosted environments. The key is sent only in Google's `x-goog-api-key` request header and is never returned or logged. `BaseUrl`, `Model`, request timeout, output token count, and maximum hint length are configurable. The sample model is `gemini-3.5-flash-lite`; verify current model availability and quotas before deployment.

If no key is configured, or Gemini times out or returns an invalid/provider error response, the API returns a generic 503 response. Provider error bodies and credentials are not exposed. Tests use mocked `IGeminiHintClient` and an intercepted HTTP client; no real Gemini key is required.

The REST payload follows [Google's Gemini API reference](https://ai.google.dev/api/generate-content).
