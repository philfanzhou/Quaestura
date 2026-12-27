# Quaestura API Specification

This document defines the complete HTTP API of the `Quaestura` service. Business endpoints return structured JSON responses; hosted-auth navigation endpoints may redirect and follows [`docs/development/ErrorHandling.md`](../development/ErrorHandling.md).

## 1. General conventions

### 1.1 Authentication

Every business `/admin/*` endpoint requires authentication: existing clients use JWT Bearer, and the admin SPA uses the hosted server session with CSRF on writes (see [Authentication.md](../development/Authentication.md)):

```
Authorization: Bearer <jwt-token>
```

The JWT is issued by SignaCore and contains the `sub` (userId) and `role` (teacher/assistant/admin/student) claims. The server reads the userId from the JWT; **request bodies no longer contain a userId field**.

A missing or invalid JWT → 401 Unauthorized (returned by the authentication middleware).

> Exception: `POST /admin/auth/login`, `POST /admin/auth/callback`, and `/admin/auth/oidc/*` protocol/session endpoints are anonymous (see [§2.6](#26-admin-authentication-adminauth)).

### 1.2 Response format

**Success response (single record)**:

```json
{
  "success": true,
  "data": { ... }
}
```

**Success response (list/paginated)**:

```json
{
  "success": true,
  "data": [ ... ],
  "total": 100,
  "page": 1,
  "pageSize": 10,
  "totalPages": 10
}
```

**Error response**:

```json
{
  "success": false,
  "message": "Human-readable error message in English",
  "errorCode": "QUAESTURA_XXX_YYY"
}
```

### 1.3 Common fields

- All ID fields are UUID strings (such as `00000000-0000-0000-0000-000000000001`)
- All timestamps are ISO 8601 UTC strings (such as `2026-07-02T10:00:00.000Z`)
- Question creation, question search and batch knowledge binding require a subject from 1–9 and a grade from 1–12, as defined by the [shared constants](../../src/Common/Constants/). Each code is checked independently.
- All messages and error messages are in English

### 1.4 Common query parameters

| Parameter | Type | Required | Default | Description |
|------|------|------|--------|------|
| `page` | int | No | 1 | Page number (starting at 1) |
| `size` | int | No | 10 | Page size (maximum 100) |

## 2. Endpoints

### Internal worksheet reader

A trusted Teacher Portal can use `/internal/v1/worksheet-catalog/questions` (GET),
`/questions/batch-get` (POST under the same prefix) and `/tags` (GET under the same prefix).
They follow the corresponding catalog read contracts below. Configure the same secret
`WorksheetCatalog:ReaderKey` on both services and send it as `X-Worksheet-Reader`.
An unset or incorrect key denies access. Restrict this route to the internal network.
The credential grants no catalog writes. The portal must enforce its teacher, subject and learner boundaries.

### 2.1 Question management `/admin/questions`

#### GET `/admin/questions`

Search/paginate questions.

**Query parameters**:

| Parameter | Type | Required | Description |
|------|------|------|------|
| `keyword` | string | No | Stem keyword (matches `question_content.content`) |
| `level` | int | No | Difficulty level (applied when > 0) |
| `type` | int | No | Question type (applied when > 0) |
| `subject` | int | **Yes** | Subject |
| `grade` | int | **Yes** | Grade |
| `tagId` | UUID | No | Filter by this tag before counting and paging |
| `page` | int | No | Default 1 |
| `size` | int | No | Default 10, maximum 100 |

**Response 200**:

```json
{
  "success": true,
  "data": [
    {
      "id": "uuid",
      "level": 1,
      "type": 1,
      "pictures": [
        {"key":"opaque1", "path":"https://...presigned-url-1", "printWidthMm":80},
        {"key":"opaque2", "path":"https://...presigned-url-2", "printWidthMm":35}
      ],
      "picturePaths": ["https://...presigned-url-1", "https://...presigned-url-2"],
      "content": "Question stem",
      "correctAnswer": "Correct answer",
      "analysis": "Explanation",
      "userId": "uuid",
      "studentId": "uuid",
      "subject": 1,
      "grade": 7,
      "createdAt": "2026-07-02T10:00:00.000Z",
      "updatedAt": "2026-07-02T10:00:00.000Z"
    }
  ],
  "total": 100,
  "page": 1,
  "pageSize": 10,
  "totalPages": 10
}
```

**Errors**:
- 400 `QUAESTURA_VALIDATION_FAILED` — subject/grade missing or invalid

#### GET `/admin/questions/{id}`

Get question details.

**Path parameters**:

| Parameter | Type | Description |
|------|------|------|
| `id` | UUID | Question ID |

**Response 200**:

```json
{
  "success": true,
  "data": {
    "id": "uuid",
    "level": 1,
    "type": 1,
    "pictures": [{"key":"opaque1", "path":"https://...presigned-url", "printWidthMm":80}],
    "picturePaths": ["https://...presigned-url"],
    "content": "Question stem",
    "correctAnswer": "Correct answer",
    "analysis": "Explanation",
    "userId": "uuid",
    "studentId": "uuid",
    "subject": 1,
    "grade": 7,
    "createdAt": "2026-07-02T10:00:00.000Z",
    "updatedAt": "2026-07-02T10:00:00.000Z"
  }
}
```

**Errors**:
- 400 `QUAESTURA_VALIDATION_INVALID_ID` — invalid ID format
- 404 `QUAESTURA_QUESTION_NOT_FOUND` — question does not exist

#### POST `/admin/questions/batch-get`

Read question details in the supplied order. Send a JSON object with an `ids` array containing 1 to 100 UUIDs. Each occurrence counts toward the limit. The endpoint accepts the same authenticated users as question details. Cookie-authenticated clients follow the existing [CSRF rules for POST requests](../development/Authentication.md).

```json
{
  "ids": ["10000000-0000-0000-0000-000000000003", "10000000-0000-0000-0000-000000000001"]
}
```

A successful request returns HTTP 200 with `{ "success": true, "data": [...] }`. The array contains one entry per input position, including repeated IDs. Each entry has the requested `id` and a `question` with the same fields and picture URL handling as the single-question detail endpoint. A missing question has an explicit null value, for example:

```json
{ "id": "10000000-0000-0000-0000-000000000001", "question": null }
```

The response is also HTTP 200 when all requested questions are missing. An absent, empty or oversized ID list or a malformed UUID returns HTTP 400.

#### POST `/admin/questions`

Upload/update a question (multipart/form-data).

**Form fields**:

| Field | Type | Required | Description |
|------|------|------|------|
| `question` | string (JSON) | **Yes** | `QuestionPayload` JSON string |
| `content` | string (JSON) | No | `QuestionContentPayload` JSON string |
| `subject` | int (form) | **Yes** | Subject |
| `grade` | int (form) | **Yes** | Grade |
| `pictures` | file[] | No | JPEG/PNG/GIF/WebP/BMP (≤ 10 MB each) or a [line diagram](#svg-line-diagrams) (≤ 512 KiB) |

> `userId` is read from the JWT (`sub` claim), no longer from a form field.

**QuestionPayload**:

An omitted, null, empty or whitespace-only `id` creates a question. Any other value must be a UUID string identifying the question to update.

```json
{
  "id": "uuid (optional, present = update, absent = create)",
  "level": 1,
  "type": 1,
  "pictureWidthsMm": [80, 35, 35, 35, 35],
  "studentId": "uuid (optional)"
}
```

**QuestionContentPayload**:

```json
{
  "content": "Choose the view of this solid. [[image:1]]",
  "contentFormat": "rich",
  "options": ["[[image:2]]", "[[image:3]]", "[[image:4]]", "[[image:5]]"],
  "sources": ["Grade 9 mathematics mock exam"],
  "correctAnswer": "Correct answer",
  "analysis": "Explanation"
}
```

Read the updated question after replacing pictures. Previous URLs for replaced, exclusively owned
uploads can stop working as soon as the edit commits. Concurrent uploads can finish
in a different order than they started. Replacements are serialized at persistence,
and the last committed edit determines the current pictures. The server checks image
references against the latest content before saving. A concurrent delete or conflicting
classification can still reject an edit after its private files have been uploaded.
After a disconnect during an upload, the server attempts to remove the completed
files from that create or edit before handing them to persistence.
A disconnected request can be canceled while waiting for admission, reading the
question or waiting to persist staged files. Once handed to persistence an edit can
still commit. Reload the question before retrying after a timeout.

Supply optional `pictureWidthsMm` in multipart `question` JSON with one number per uploaded file, in upload order. The default for new or replacement files is 60 mm each. Legacy entries containing a path alone also use 60 mm. Existing numeric widths remain unchanged. The valid range is 1–182 mm inclusive. Edits without new files preserve the stored pictures and widths. Omit the widths on such edits. The old question-level `width` and `height` fields have been retired.

The example uses five multipart pictures in upload order. In a rich stem or any option,
`[[image:1]]` refers to the first picture of this question. The same index addresses
the returned `picturePaths` list after URLs are resolved. Keep picture slots in the same
order when replacing files, or send updated references with the replacement. Out-of-range
references reject the edit. Unreferenced pictures remain available in the detail gallery.

Use `$...$` for inline LaTeX, `$$...$$` for display LaTeX, and `\$` for a literal
dollar sign in rich text. Plain stems (the default for new and historical questions)
are displayed literally. Options use rich text and are returned in presentation order.
Sources are optional names. In an update, omitting a field or sending null retains its
value. Sending an empty array clears that list. Read responses return `[]` for absent
lists and `plain` for an unmarked stem. Answers and explanations remain per question.

**Response 200**:

```json
{
  "success": true,
  "data": { "id": "uuid" }
}
```

**Errors**:
- 400 `QUAESTURA_VALIDATION_FAILED` — includes a malformed question ID or an out-of-range classification. On edit, only changed classification fields must be in range. Keep an existing legacy code to edit other fields or correct one code at a time. A rejected edit leaves the question and its pictures unchanged. Legacy questions can still be retrieved by ID.
- 400 `QUAESTURA_VALIDATION_INVALID_IMAGE` — invalid image format/size
- 404 `QUAESTURA_QUESTION_NOT_FOUND` — the update ID is valid but the question does not exist
- 422 `QUAESTURA_QUESTION_WOULD_BE_EMPTY` — the edit would remove the last nonblank stem or picture from a question. The entire edit is rejected. An omitted or null stem keeps the stored text, and omitting picture files keeps the existing pictures. An already empty question remains editable.
- 422 `QUAESTURA_QUESTION_CLASSIFICATION_CONFLICT` — a change of subject or grade conflicts with one or more bound knowledge points. The Problem Details field `conflictingKnowledgePoints` lists every conflicting point in ID order. Each entry has `id`, `name`, `subject` and `grade`. A point with an unspecified subject or grade reports null for that field.

For example, moving a question to grade 8 while it still references a grade 7 point returns a conflict entry such as `{"id":"10000000-0000-0000-0000-000000000001","name":"Angles","subject":2,"grade":7}`. The rejected edit preserves the entire question, including its content, answers, pictures and bindings. A request to change the subject or grade uploads pictures only after the conflict check. An unchanged classification at preflight is checked again under the row lock if another writer changes it during upload. Editing without changing the classification continues to work even for historical mismatches. The service never automatically removes bindings during an edit.

#### DELETE `/admin/questions/{id}`

Delete a question and its knowledge point associations. A knowledge point remains protected from edits and deletion while another question references it. Deleting its last referencing question clears the reference flag in the same transaction.

**Path parameters**:

| Parameter | Type | Description |
|------|------|------|
| `id` | UUID | Question ID |

**Response 200**:

```json
{
  "success": true,
  "data": { "id": "uuid", "deleted": true }
}
```

**Errors**:
- 400 `QUAESTURA_VALIDATION_INVALID_ID` — invalid ID format
- 404 `QUAESTURA_QUESTION_NOT_FOUND` — question does not exist

### 2.2 Knowledge point management `/admin/knowledges`

#### GET `/admin/knowledges`

List/search/paginate knowledge points.

**Query parameters**:

| Parameter | Type | Required | Description |
|------|------|------|------|
| `parentId` | UUID | No | Parent node ID (top-level nodes are returned when omitted) |
| `grade` | int | No | Filter by grade |
| `subject` | int | No | Filter by subject (must be used together with `grade`) |
| `name` | string | No | Fuzzy search by name (LIKE) |
| `page` | int | No | Default 1 |
| `size` | int | No | Default 10, maximum 100 |

**Response 200**:

```json
{
  "success": true,
  "data": [
    {
      "id": "uuid",
      "parentId": "uuid or null",
      "name": "Simple present tense",
      "description": "Description",
      "createdBy": "uuid",
      "createdAt": "2026-07-02T10:00:00.000Z",
      "isReferenced": false,
      "subject": 1,
      "grade": 7,
      "updatedBy": "uuid",
      "updatedAt": "2026-07-02T10:00:00.000Z"
    }
  ],
  "total": 50,
  "page": 1,
  "pageSize": 10,
  "totalPages": 5
}
```

#### GET `/admin/knowledges/{id}`

Knowledge point details.

**Response 200**:

```json
{
  "success": true,
  "data": {
    "id": "uuid",
    "parentId": "uuid",
    "name": "...",
    ...
  }
}
```

**Errors**:
- 400 `QUAESTURA_VALIDATION_INVALID_ID`
- 404 `QUAESTURA_KNOWLEDGE_NOT_FOUND`

#### POST `/admin/knowledges`

Create or update a knowledge point (updates when id is present, creates when empty).

Omitting `parentId` or sending `null`, an empty string, or whitespace places the point at the root. A nonblank `parentId` must be a valid UUID. A malformed value returns 400 before the point is created or updated.

**Request body**:

```json
{
  "id": "uuid (optional)",
  "parentId": "uuid (optional)",
  "name": "Knowledge point name",
  "description": "Description (optional)",
  "subject": 1,
  "grade": 7
}
```

> `userId` is read from the JWT and written to `created_by` / `updated_by`.

**Response 200**:

```json
{
  "success": true,
  "data": { "id": "uuid" }
}
```

**Errors**:
- 400 `QUAESTURA_VALIDATION_FAILED`
- 409 `QUAESTURA_KNOWLEDGE_DUPLICATE` — the same (subject, grade, name) already exists
- 422 `QUAESTURA_KNOWLEDGE_REFERENCED` — referenced by questions, cannot be updated
- 422 `QUAESTURA_KNOWLEDGE_CYCLE` — the new parent is the point itself, one of its descendants, or a point whose ancestor chain already contains a cycle. The entire edit is rejected, including changes to other fields. Existing parent links are checked only when a move is requested.

#### DELETE `/admin/knowledges/{id}`

Delete a knowledge point.

**Response 200**:

```json
{
  "success": true,
  "data": { "id": "uuid", "deleted": true }
}
```

**Errors**:
- 400 `QUAESTURA_VALIDATION_INVALID_ID`
- 404 `QUAESTURA_KNOWLEDGE_NOT_FOUND`
- 422 `QUAESTURA_KNOWLEDGE_REFERENCED`

#### Change requests for referenced knowledge points

Call `POST /admin/knowledges/{id}/change-requests` with a JSON object such as `{"name":"Triangle"}` or `{"description":null}`. Supply only `name` and/or `description`. An omitted field keeps its value and an explicit null clears the description. A name must have 1–255 characters after trimming. Unknown fields, invalid types and unchanged text return 400. A missing point returns 404. An unreferenced point returns 422 and can be edited with the existing update endpoint.

A successful submission returns 201 with the receipt in `data` and its URL in `Location`. Save the receipt ID. Poll `GET /admin/knowledge-change-requests/{id}` using the same calling identity. It returns 200 with `data.id`, `knowledgeId`, `originalName`, `originalDescription`, `proposedName`, `proposedDescription`, `submittedBy`, `submittedAt`, `status`, `reviewedAt` and `reviewNote`. Unknown IDs and receipts belonging to another caller both return 404. Identities are scoped to the verified issuer and client (`client_id` or `azp`), falling back to the verified subject when the token has no client claim. Multiple users of one identified client share its receipts. The calling service owns any finer-grained access control.

| Status | Catalog effect |
|---|---|
| `pending` | The proposed text is visible on the receipt. The original point still serves its official text. |
| `approved` | The approved text is visible on the same point ID and all its question bindings. |
| `rejected` | The receipt includes the administrator's reason. The catalog keeps its current text. |
| `stale` | The target changed or disappeared before approval. Read the current point and submit a fresh proposal if appropriate. |

In the hosted admin page, open **知识点管理 → 待审核申请**. The queue compares the submitted snapshot with the proposal and shows the current text when the snapshot is stale.

| Hosted administrator endpoint | Result |
|---|---|
| `GET /admin/knowledge-change-requests?page=1` | Pending requests, oldest first, 20 per page. Each item has `request`, `currentName`, `currentDescription`, `referenceCount` and `isStale`. Top-level `hasMore` indicates another page. |
| `POST /admin/knowledge-change-requests/{id}/approve` | No request body. On success returns 200 and applies the text and review decision together. |
| `POST /admin/knowledge-change-requests/{id}/reject` | Send `{"reason":"Please clarify the definition."}` (1–1000 characters after trimming). On success returns 200 and records the reason. |

Review operations require a hosted administrator session. Writes require the existing CSRF token. Approval compares the original text and update timestamp with the current point, including after its last question is unbound. Approving an outdated proposal closes it as `stale` and returns 409. Concurrent decisions or repeated decisions can return 409; reload the queue or receipt before acting again. A duplicate name within the subject and grade returns 409 and leaves the proposal pending for rejection.

### 2.3 Question–knowledge point associations `/admin/question-knowledges`

#### POST `/admin/question-knowledges/batch-tag`

Tag multiple questions with the same knowledge point in one batch. Each question and the knowledge point must both match the requested subject and grade. Missing records, mismatches, and existing bindings are skipped. `taggedCount` counts newly created bindings.

**Request body**:

```json
{
  "questionIds": ["uuid", "uuid"],
  "knowledgeId": "uuid",
  "subject": 1,
  "grade": 7
}
```

**Response 200**:

```json
{
  "success": true,
  "data": { "taggedCount": 2 }
}
```

**Errors**:
- 400 `QUAESTURA_VALIDATION_FAILED`

#### GET `/admin/question-knowledges`

Query associations (one of two modes).

**Query parameters** (exactly one of `questionId` or `knowledgeId` must be provided):

| Parameter | Type | Required | Description |
|------|------|------|------|
| `questionId` | UUID | Conditional | Query all knowledge point associations of a question |
| `knowledgeId` | UUID | Conditional | Query all question IDs of a knowledge point (paginated) |
| `page` | int | No | Default 1 (`knowledgeId` mode only) |
| `size` | int | No | Default 10 (`knowledgeId` mode only) |

**Response 200 (questionId mode)**: Each association reports the question's stored subject and grade.

```json
{
  "success": true,
  "data": [
    {
      "id": "uuid",
      "questionId": "uuid",
      "knowledgeId": "uuid",
      "weight": 1.0,
      "subject": 1,
      "grade": 7
    }
  ]
}
```

**Response 200 (knowledgeId mode)**:

```json
{
  "success": true,
  "data": [
    {
      "id": "uuid",
      "level": 1,
      "type": 1,
      "picturePaths": ["https://..."],
      "content": "...",
      "subject": 1,
      "grade": 7,
      "createdAt": "2026-07-02T10:00:00.000Z",
      "updatedAt": "2026-07-02T10:00:00.000Z"
    }
  ],
  "total": 50,
  "page": 1,
  "pageSize": 10,
  "totalPages": 5
}
```

**Errors**:
- 400 `QUAESTURA_VALIDATION_FAILED` — neither questionId nor knowledgeId provided

#### DELETE `/admin/question-knowledges`

Remove all knowledge point associations of a question.

**Query parameters**:

| Parameter | Type | Required | Description |
|------|------|------|------|
| `questionId` | UUID | **Yes** | Question ID |

**Response 200**:

```json
{
  "success": true,
  "data": { "questionId": "uuid", "removed": true }
}
```

### 2.4 Tag management `/admin/tags`

A Tag is a free-form label parallel to Knowledge (no hierarchy, not bound to subject/grade). It is meant for ad-hoc tagging of questions by teachers ("Midterm focus", "Frequently tested", "Error-prone", and so on).

#### Permission matrix

| Endpoint | Required role | Ownership check |
|------|---------|---------|
| `GET /admin/tags` | Any authenticated user (including student) | None |
| `GET /admin/tags/{id}` | Any authenticated user | None |
| `POST /admin/tags` (create) | teacher / assistant / admin | None |
| `POST /admin/tags` (update) | teacher / assistant / admin | Requires `CreatedBy == current userId` |
| `DELETE /admin/tags/{id}` | teacher / assistant / admin | Requires `CreatedBy == current userId` |

#### GET `/admin/tags`

List/search tags.

**Query parameters**:

| Parameter | Type | Required | Description |
|------|------|------|------|
| `name` | string | No | Fuzzy search by name (`Contains` match, portable across databases) |
| `sortBy` | string | No | `usageCount` (descending by reference count) or empty (ascending by `name`) |
| `page` | int | No | Default 1 |
| `size` | int | No | Default 10, maximum 100 |

**Response 200**:

```json
{
  "success": true,
  "data": [
    {
      "id": "uuid",
      "name": "Midterm focus",
      "color": "#FF6B6B",
      "description": "Key points for the midterm exam",
      "createdBy": "uuid",
      "createdAt": "2026-07-02T10:00:00.000Z",
      "usageCount": 12
    }
  ],
  "total": 50,
  "page": 1,
  "size": 10,
  "totalPages": 5
}
```

#### GET `/admin/tags/{id}`

Tag details.

**Response 200**:

```json
{
  "success": true,
  "data": {
    "id": "uuid",
    "name": "Midterm focus",
    "color": "#FF6B6B",
    "description": "Key points for the midterm exam",
    "createdBy": "uuid",
    "createdAt": "2026-07-02T10:00:00.000Z",
    "usageCount": 12
  }
}
```

**Errors**:
- 400 `QUAESTURA_VALIDATION_INVALID_ID`
- 404 `QUAESTURA_TAG_NOT_FOUND`

#### POST `/admin/tags`

Create or update a tag (updates when id is present, creates when empty).

**Role**: teacher / assistant / admin (students cannot call it; returns 403)

**Ownership**: in update mode, only a user with `tag.CreatedBy == current userId` can update it; otherwise 403 is returned

**Request body**:

```json
{
  "id": "uuid (optional)",
  "name": "Midterm focus",
  "color": "#FF6B6B (optional, HEX format)",
  "description": "Key points for the midterm exam (optional)"
}
```

> `userId` is read from the JWT and written to `created_by`.

**Response 200**:

```json
{
  "success": true,
  "data": { "id": "uuid" }
}
```

**Errors**:
- 400 `QUAESTURA_VALIDATION_FAILED` — name missing or invalid color format
- 403 `QUAESTURA_FORBIDDEN` — called by a student
- 403 `QUAESTURA_FORBIDDEN_NOT_OWNER` — updating a tag created by someone else
- 409 `QUAESTURA_TAG_DUPLICATE` — a tag with the same name already exists

#### DELETE `/admin/tags/{id}`

Delete a tag only when no questions reference it. The `usageCount` returned by tag detail and list endpoints counts current question–tag bindings. Popularity sorting uses this same count before pagination. Deleting a question immediately removes its contribution once the deletion commits. A concurrent binding that commits first protects the tag and deletion returns 422.

**Role**: teacher / assistant / admin

**Ownership**: only a user with `tag.CreatedBy == current userId` can delete it; otherwise 403 is returned

**Response 200**:

```json
{
  "success": true,
  "data": { "id": "uuid", "deleted": true }
}
```

**Errors**:
- 400 `QUAESTURA_VALIDATION_INVALID_ID`
- 403 `QUAESTURA_FORBIDDEN` — called by a student
- 403 `QUAESTURA_FORBIDDEN_NOT_OWNER` — deleting a tag created by someone else
- 404 `QUAESTURA_TAG_NOT_FOUND`
- 422 `QUAESTURA_TAG_REFERENCED` — the tag is still referenced by questions

### 2.5 Question–tag associations `/admin/question-tags`

#### POST `/admin/question-tags/batch-tag`

Tag multiple questions with multiple tags in one batch (existing associations are skipped automatically).

**Role**: any authenticated user (students can call it to tag the questions behind their own mistakes)

**Request body**:

```json
{
  "questionIds": ["uuid", "uuid"],
  "tagIds": ["uuid", "uuid"]
}
```

**Response 200**:

```json
{
  "success": true,
  "data": { "taggedCount": 4 }
}
```

**Errors**:
- 400 `QUAESTURA_VALIDATION_FAILED` — questionIds/tagIds empty
- 404 `QUAESTURA_TAG_NOT_FOUND` — any tagId does not exist

#### GET `/admin/question-tags`

Query associations (one of two modes).

**Query parameters** (exactly one of `questionId` or `tagId` must be provided):

| Parameter | Type | Required | Description |
|------|------|------|------|
| `questionId` | UUID | Conditional | Query all tag associations of a question |
| `tagId` | UUID | Conditional | Query all questions associated with a tag (paginated) |
| `page` | int | No | Default 1 (`tagId` mode only) |
| `size` | int | No | Default 10 (`tagId` mode only) |

**Response 200 (questionId mode)**:

```json
{
  "success": true,
  "data": [
    {
      "id": "uuid",
      "questionId": "uuid",
      "tagId": "uuid",
      "tagName": "Midterm focus",
      "tagColor": "#FF6B6B",
      "createdAt": "2026-07-02T10:00:00.000Z"
    }
  ]
}
```

**Response 200 (tagId mode)**:

```json
{
  "success": true,
  "data": [
    {
      "id": "uuid",
      "level": 1,
      "type": 1,
      "picturePaths": ["https://..."],
      "content": "...",
      "subject": 1,
      "grade": 7,
      "createdAt": "2026-07-02T10:00:00.000Z",
      "updatedAt": "2026-07-02T10:00:00.000Z"
    }
  ],
  "total": 50,
  "page": 1,
  "size": 10,
  "totalPages": 5
}
```

**Errors**:
- 400 `QUAESTURA_VALIDATION_FAILED` — neither questionId nor tagId provided

#### DELETE `/admin/question-tags`

Remove associations.

**Query parameters**:

| Parameter | Type | Required | Description |
|------|------|------|------|
| `questionId` | UUID | **Yes** | Question ID |
| `tagId` | UUID | No | When omitted, removes all tags of the question; when provided, removes only that tag |

**Response 200**:

```json
{
  "success": true,
  "data": { "questionId": "uuid", "tagId": "uuid (if specified)", "removed": true }
}
```

### 2.6 Admin authentication `/admin/auth`

The retired password entry and the independent role callback are anonymous. See
[Authentication §6](../development/Authentication.md#6-retired-password-login-and-role-callback).
Both retain the single-value security response headers (`no-store`, `no-cache`, `nosniff`, `DENY`,
`no-referrer`, and API-only CSP) described in
[Authentication §6.1](../development/Authentication.md#61-response-security-headers).
These headers also cover hosted entries, but do not apply to unmarked business/health/SPA routes.

#### POST `/admin/auth/login`

**Retired, breaking change:** every request returns 410 `application/problem+json`. There is no
password exchange or legacy success/message/token response. No body binding or reading occurs,
including malformed JSON, forms, plain text and empty input, with or without obsolete credentials
or an existing opaque session Cookie. The server contacts no identity endpoint and changes no
session. A disconnected client is not guaranteed to receive the response.

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.11",
  "title": "Password sign-in is no longer available.",
  "status": 410,
  "errorCode": "quaestura.auth.password_login_retired",
  "quaesturaErrorCode": "QUAESTURA_PASSWORD_LOGIN_RETIRED",
  "correlationId": "0123456789abcdef0123456789abcdef"
}
```

Only the mapped retired POST selects Bearer before anonymous dispatch to avoid hosted Cookie
antiforgery parsing a form body. The existing Bearer message-received event also stops only on
that metadata before credential validation/JWKS retrieval, including a cold cache. Other routes
retain the original event chain and unsafe Cookie CSRF enforcement.

#### POST `/admin/auth/callback`

Role callback invoked by SignaCore while it issues a token for the Quaestura application.

**Request body** (as sent by SignaCore):

```json
{
  "user_id": "<SignaCore user id>"
}
```

**Response 200**:

```json
{
  "roles": ["admin"]
}
```

`roles` is `["admin"]` when `user_id` is listed in the PostgreSQL administrator roster (case-insensitive); otherwise, including a missing body or empty `user_id`, it is `[]`.

### 2.7 Health probes `/health/live`, `/health/ready`, `/health`

All three routes are anonymous and served by the shared ServiceMantle health endpoints; they use the fixed JSON probe envelope below, not the business `{"success": ..., "data": ...}` format, and never carry the admin-auth security header baseline.

#### GET `/health/live`

Liveness. Always `200` while the endpoint executes; it never resolves the readiness evidence and never touches the database.

**Response 200**:

```json
{ "status": "live" }
```

#### GET `/health/ready` and GET `/health`

Readiness. `/health` is an alias of `/health/ready` (it previously returned a fixed `200 {"status":"Healthy"}` — that body is gone). Each request evaluates the current evidence fresh: the shared process-local startup receipt plus a scoped `MappedSchema` probe: zero-row SELECTs over every EF-mapped table and column. Before startup succeeds there is zero database I/O; the non-relational Testing adapter retains its minimal tag query. Nothing is cached and nothing is written.

**Response 200** (ready — initialization succeeded and the database answered this request):

```json
{
  "status": "ready",
  "phase": "completed",
  "migrationStatus": "succeeded",
  "databaseStatus": "reachable",
  "errorCode": null
}
```

**Response 503** (not ready — every failure mode fails closed; `phase`/`migrationStatus`/`databaseStatus` keep the observed values, `errorCode` carries one fixed safe code):

| Scenario | `status` | `errorCode` |
|------|------|------|
| Initialization not started or running | `not_ready` | `health.startup_incomplete` (`pendingSetup`, actual receipt state, `unreachable`) |
| Initialization failed | `not_ready` | `health.startup_failed` (`pendingSetup`, `failed`, `unreachable`) |
| This request's connection probe failed | `not_ready` | `health.database_unreachable` |
| Mapped table/column missing or SELECT privilege revoked | `not_ready` | `health.schema_unavailable` (`completed`, `failed`, `reachable`; process receipt unchanged) |
| Readiness evidence missing, unresolvable, or throwing (including authentication-class failures) | `not_ready` | `health.probe_failed` (the three state fields are `null`) |
| Readiness evidence exceeded the probe timeout (5 s by default) | `not_ready` | `health.probe_timeout` (the three state fields are `null`) |

Failures never expose driver details, SQL, or connection strings: the PostgreSQL classifier distinguishes connection failure from unreadable schema; unclassified failures propagate to the endpoint's safe `health.probe_failed` response. These 0.3.0 classifications and the `pendingSetup` pre-startup phase replace the former tag-only evidence and single database-failure classification. Callers aborting a probe observe their own cancellation instead of a synthesized 200/503. A successful probe proves mapped tables and columns are readable, not constraints, indexes, business correctness, S3 availability, or whether the database stays reachable after the response.

## 3. Error code dictionary

| errorCode | HTTP status | Description |
|-----------|----------|------|
| `QUAESTURA_VALIDATION_FAILED` | 400 | Request parameter validation failed (FluentValidation) |
| `QUAESTURA_VALIDATION_INVALID_ID` | 400 | ID is not a UUID |
| `QUAESTURA_VALIDATION_INVALID_IMAGE` | 400 | Invalid image format/size |
| `QUAESTURA_FORBIDDEN` | 403 | Authenticated but insufficient role (for example, a student calling a tag write endpoint) |
| `QUAESTURA_FORBIDDEN_NOT_OWNER` | 403 | Ownership check failed (updating/deleting a tag created by someone else) |
| `QUAESTURA_QUESTION_NOT_FOUND` | 404 | Question does not exist |
| `QUAESTURA_QUESTION_CLASSIFICATION_CONFLICT` | 422 | Bound knowledge points conflict with the requested subject or grade |
| `QUAESTURA_QUESTION_WOULD_BE_EMPTY` | 422 | The edit would leave a previously nonempty question without a stem or picture |
| `QUAESTURA_KNOWLEDGE_NOT_FOUND` | 404 | Knowledge point does not exist |
| `QUAESTURA_KNOWLEDGE_DUPLICATE` | 409 | The same (subject, grade, name) already exists |
| `QUAESTURA_KNOWLEDGE_REFERENCED` | 422 | Knowledge point is referenced and cannot be updated/deleted |
| `QUAESTURA_KNOWLEDGE_CYCLE` | 422 | The parent change would create a circular reference |
| `QUAESTURA_TAG_NOT_FOUND` | 404 | Tag does not exist |
| `QUAESTURA_TAG_DUPLICATE` | 409 | A tag with the same name already exists |
| `QUAESTURA_TAG_REFERENCED` | 422 | Tag is still referenced by questions and cannot be deleted |
| `QUAESTURA_INTERNAL_ERROR` | 500 | Internal service error (redacted) |
| `QUAESTURA_UNAVAILABLE` | 503 | Dependency unavailable |

> 401 Unauthorized is returned directly by the authentication middleware, without an errorCode (empty response body).

## 4. Examples

> These non-browser examples use `Authorization: Bearer <jwt-token>`. The admin SPA uses Cookie authentication and `X-SignaCore-CSRF` on unsafe requests.

### 4.1 Create a knowledge point

```bash
curl -X POST http://localhost:5007/admin/knowledges \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer <jwt-token>" \
  -d '{
    "name": "Simple present tense",
    "subject": 1,
    "grade": 7
  }'
```

### 4.2 Search questions

```bash
curl "http://localhost:5007/admin/questions?subject=1&grade=7&keyword=present%20tense&page=1&size=10" \
  -H "Authorization: Bearer <jwt-token>"
```

### 4.3 Upload a question

```bash
curl -X POST http://localhost:5007/admin/questions \
  -H "Authorization: Bearer <jwt-token>" \
  -F 'question={"level":1,"type":1,"pictureWidthsMm":[80]}' \
  -F 'content={"content":"Question content","correctAnswer":"Answer","analysis":"Explanation"}' \
  -F 'subject=1' \
  -F 'grade=7' \
  -F 'pictures=@/path/to/test.jpg'
```

### 4.4 Batch tagging

```bash
curl -X POST http://localhost:5007/admin/question-knowledges/batch-tag \
  -H "Content-Type: application/json" \
  -H "Authorization: Bearer <jwt-token>" \
  -d '{
    "questionIds": ["q1-uuid", "q2-uuid"],
    "knowledgeId": "k-uuid",
    "subject": 1,
    "grade": 7
  }'
```

## Hosted-auth endpoints

The hosted-auth routes under `/admin/auth/oidc` run on the framework's own OpenID Connect
handler (the `SignaCore.Client.AspNetCore` client package is removed). They are anonymous protocol
entry points, always registered when Authority, ClientId, ClientSecret, and
RedirectUri are nonblank; `AdminOidc:Enabled` is ignored. With any missing/empty/whitespace field,
every hosted entry returns 503 safe Problem Details (`Hosted sign-in is not configured.`,
`quaestura.oidc.not_configured`, `QUAESTURA_OIDC_NOT_CONFIGURED`, correlation id) and no Cookie.
The Host still starts with SPA/health/Bearer and no hosted protocol state. Missing fields take
precedence over invalid optional fields; complete invalid configuration keeps fail-fast validation.
See [registered client/configuration](../development/Authentication.md#7-hosted-administrator-login).
The role callback is preserved; password POST is retired as specified above.

| Method / path | Result when configured |
| --- | --- |
| GET `/admin/auth/oidc/start?returnUrl=/questions` | 302 to hosted authorization; target must be local and cannot loop into hosted-auth routes |
| GET `/admin/auth/oidc/callback` | Framework state/issuer/code/ID-token processing, then strict admin access-token admission; success sets opaque session cookie and returns locally; failed admission 403 |
| GET `/admin/auth/oidc/session` | `{authenticated,requiresReauthentication,displayName,authorization}`; absent/unknown/expired session needs reauthentication |
| GET `/admin/auth/oidc/csrf` | `{token}` plus antiforgery cookie; send `X-SignaCore-CSRF` on session writes |
| GET `/admin/auth/oidc/signin-failed` | Fixed safe 400 Problem Details |
| POST `/admin/auth/oidc/logout` | Valid CSRF: 200 `{outcome:"prepared",logoutUrl:"..."}` or `{outcome:"local_only"}`; missing/wrong CSRF 403 with no side effect |
| GET `/admin/auth/oidc/logout/return` | One-time protected-state handling; success 302 to fixed landing path, failure fixed 400 |

Consumer failures use ServiceMantle-style Problem Details with `errorCode`, `quaesturaErrorCode`,
and `correlationId`; no raw query, upstream error, or token is returned. Every new entry has the
fixed security-header baseline. Tokens stay server-side; code/state/nonce are allowed only in
OAuth-required top-level navigation URLs. Browser business APIs answer 401 for missing/expired
sessions and 403 for bad CSRF. Explicit Authorization headers always retain Bearer precedence and
existing roles/ownership, including invalid headers alongside valid cookies. Logout revokes locally
before one upstream attempt; cancellation never restores a ticket or guarantees receipt of JSON.

Only completed failures on exact GET `start`, `callback`, `signin-failed`, and `logout/return`
HTML top-level navigations (`Accept: text/html;q>0`, `Sec-Fetch-Mode: navigate`,
`Sec-Fetch-Dest: document`) are projected to `/login?reason=<fixed value>`. Sign-in reasons are
`cancelled`, `provider_unavailable`, `requires_reauthentication`, `denied`, and `signin_failed`;
logout-return failure is `logout_failed`. Input query data is never reflected. JSON, fetch/cors,
missing navigation headers, HTML quality zero, and business API responses retain their existing
status and body. The package handles logout-return correlation and Cookie deletion first. The SPA
requires explicit enabling, the default CSRF header, and the fixed landing
`/login?reason=signed_out`; see [Deployment](../development/Deployment.md#hosted-login-rollout).

## Printable answer space

Question responses include answerSpaceMm in millimeters. Creation defaults to 5 for types 1–3, 10 for type 4, 40 for calculation (6), and 80 for type 5 or unknown. A supplied nonnegative value overrides the default. Ordinary edits omitting it preserve the setting. PUT /admin/questions/{id}/answer-space takes {"answerSpaceMm":0} or null for the type default. The same controls appear in question detail.

POST /internal/v1/worksheet-catalog/questions/printable uses the reader key and batch-get request shape. It returns ordered id/question pairs with printable fields, spacing, updatedAt and an opaque 64-bit integer `layoutRevision` that preserves the full update timestamp. Missing IDs have null questions. Answers, explanations and uploader information are excluded.

### Published re-practice layout

POST `/internal/v1/worksheet-catalog/questions/print-layout` accepts an array of 1–20 distinct question edits from Exercita after publication. Configure the same dedicated secret of at least 32 characters as `WorksheetCatalog:LayoutKey` here and `Repractice:CatalogLayoutKey` in Exercita. Send it in `X-Worksheet-Layout` on the internal network. A missing key or one shared with the reader disables writes. Deploy this endpoint before enabling the caller. The existing storage needs no migration. Drain pending caller retries before rollback.

Each edit requires `id` and the integer `layoutRevision` from the printable read. Provide a nonnegative `answerSpaceMm` (zero is valid), a sparse `pictureWidthsMm` map of current picture keys to 1–182 mm widths, or both. Omitted or null fields preserve their values. The endpoint rejects unknown fields and invalid ranges. It preserves stored image paths, order, image bytes and all question content. Only actual differences advance the question timestamp.

The response includes `success` and `skipped` (IDs missing, at a different revision or with mismatched picture keys). Skips apply to the whole question and do not block other questions. Replaying a delivered edit cannot overwrite a later revision.

### Per-picture print width

Question reads, including the internal printable batch, return ordered `pictures` entries with `key`, `path` (signed URL) and `printWidthMm`. `picturePaths` remains available for older clients. References use the same one-based ordering for both arrays. The key identifies a stored image at its current position and stays stable across URL renewal.

`PUT /admin/questions/{id}/picture-widths` takes the full list of `{ "key": "...", "printWidthMm": 65.5 }` objects in current order. Use the keys returned by the last read. A missing, moved or replaced slot returns 409. Invalid widths return 400. Save updates the question timestamp. Question detail exposes one numeric field per image. Renderers use millimeters and preserve aspect ratio within the printable area.

### SVG line diagrams

Upload using a `.svg` filename or `image/svg+xml` media type. The server validates all pictures before storage, reserializes diagrams as UTF-8 SVG and stores the canonical media type. Invalid diagrams return HTTP 400 with `quaestura.validation_invalid_image`. Raster files keep their original bytes and use the detected type. Readers still receive signed URLs in the same ordered picture slots.

The [accepted subset](../../src/Service/Validation/SvgDiagram.cs) uses the SVG namespace, a zero-origin viewBox, groups, basic shapes, text, tspan, title and desc. Use presentation attributes and hexadecimal colors, black, white or none. No DTD, processing instructions, scripts, event handlers, external resources, links, embedded images, inline styles or arbitrary stylesheets. Limit diagrams to 4,096 elements, 16 levels and 512 KiB before and after serialization.

A static diagram needs only one viewBox. For responsive diagrams, provide five direct SVG children in order. The example omits their drawing content for brevity. Each child must contain its own complete drawing.

```xml
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 60 135" data-heights-mm="90 85 55 65 28">
  <svg class="size w40" width="100%" height="100%" viewBox="0 0 40 90">...</svg>
  <svg class="size w50" width="100%" height="100%" viewBox="0 0 50 85">...</svg>
  <svg class="size w60" width="100%" height="100%" viewBox="0 0 60 55">...</svg>
  <svg class="size w80" width="100%" height="100%" viewBox="0 0 80 65">...</svg>
  <svg class="size w100" width="100%" height="100%" viewBox="0 0 100 28">...</svg>
</svg>
```

Each layer's width and height are in millimeters. Heights must match the metadata and be at most 230 mm. The outer height/width ratio must accommodate the tallest ratio. Keep the height list only on the root and all presentation attributes inside the five layers. Omit CSS when authoring. The server generates the width switches at 45, 55, 70 and 90 mm, choosing the wider layout on ties. Renderers can select that layer directly and use its own aspect ratio to avoid excess whitespace. Letter size between design widths scales with the selected drawing.

Upgrade worksheet renderers before uploading SVGs. No schema, key or configuration change is needed. Replacing an existing file still changes its picture key. Retain originals and account for draft overrides before replacing pictures. Restore compatible raster references before rolling back the renderer. Published PDFs remain unchanged.

## Administrator roster

`GET /admin/administrators` returns `{revision, userIds, actor}`. POST to the same route with
`{revision, userId, grant}` to add or remove one subject and return the new roster.
Both require a hosted administrator session and current membership for populated rosters.
POST also requires the existing CSRF header. The initial self-grant requires an independently
authorized administrator. A bearer alone cannot manage grants. A stale revision, duplicate
grant, invalid subject or removal of the final administrator returns 409. Refresh before retrying.
The callback wire format and case-insensitive matching are unchanged.
