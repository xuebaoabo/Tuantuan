# 内置 image_gen 提示记录

## 5. 0.1.4 姿态修正（2026-10-07）

内置 image_gen，真实透明背景。针对用户指出的正面姿态重复，分别生成四张独立原稿，沿用团团身份与配色；没有重做其余角色、烘焙独立符号或使用 03 的 UI。原尺寸以文件检查为准，运行图只做保留 alpha 的空白裁切、缩小和基线对齐。

### hold-note-v2-master.png

源输出：C:\Users\13959\.codex\generated_images\01a11476-ef01-7151-a597-216d15481672\exec-462391d0-1f4f-4fd5-9bef-cddd19793c32.png

```text
Use case: identity-preserve. Edit target Image 1 is the existing transparent Tuantuan hold-note sprite; Image 2 is the approved 02 UI reference, used ONLY for the little hamster reading a blue notebook at the bottom-right of the notes card, never its poster or background. Produce ONE transparent production sprite. Preserve exactly the target hamster identity: cream/caramel fur patches, broad ivory cheeks, tiny pink nose, round ears, short limbs, compact chubby silhouette, fine soft painted fur and thin warm brown outline. Change the rigid front-facing display pose into a seated three-quarter pose facing viewer-left about 30 degrees, head slightly inclined as if reading/writing. Hold a small open pale-blue notebook with two paws visibly resting on its edges, notebook tilted in perspective, blank light pages with a few faint non-text rules. Keep face visible and gentle, do not stare rigidly straight at camera. Same proportions and warm muted palette; no change to species, no clothes. Full body, including tiny feet, centered on a square canvas, consistent horizontal ground baseline at 90 percent of canvas height; all painted content fits within x=12..88 percent and y=12..90 percent. Genuine RGBA transparent background, no shadow, no glowing fringe, no background or UI, no symbols, lettering or baked badges. Crisp original rendering; not a crop of the reference.
```

### hold-list-v2-master.png

源输出：C:\Users\13959\.codex\generated_images\01a11476-ef01-7151-a597-216d15481672\exec-dabef3b0-b321-4653-8913-8a08baaecca2.png

```text
Use case identity-preserve. Target Image 1 is the existing Tuantuan transparent sprite. Image 2 is the 02 approved reference; use ONLY corresponding tiny character at bottom-right of function cards for pose, never UI/photos/poster background. Produce ONE newly rendered transparent production sprite. Preserve exactly the target hamster's identity, caramel head/back patches, ivory cheeks and belly, round pink ears, tiny pink nose, shiny black eyes, soft blush, very short limbs, chubby merged head/body, soft watercolor fur, thin brown contour. Change the rigid straight-on seated pose into a compact standing/sitting three-quarter pose turned toward viewer-left about 35 degrees. Hold a small pale-mint clipboard at the LEFT of the belly, angled in perspective, showing three teal boxes (one checked) and faint rule lines with no letters. The near paw grips the clipboard edge while the other paw gestures toward the first check. Keep a clear visible white belly on the right, all feet visible and small; do not use large feet pointed at camera. Full body isolated with generous transparent margins: square canvas, same apparent body scale as target, center x=50 percent, foot baseline y=90 percent, content inside x=12..88 percent y=12..90 percent. No scenery, floor shadow, UI, badges, symbols, motion lines, text, labels, border fringe or checkerboard art. Actual RGBA transparent background. Do not crop the reference or create a sheet of variants.
```

### reminder-v2-master.png

源输出：C:\Users\13959\.codex\generated_images\01a11476-ef01-7151-a597-216d15481672\exec-6a4afaac-690a-4365-9ba3-9cabff19603a.png

```text
Use case identity-preserve. Target Image 1 is the existing Tuantuan transparent sprite. Image 2 is the 02 approved reference; use ONLY corresponding tiny character at bottom-right of function cards for pose, never UI/photos/poster background. Produce ONE newly rendered transparent production sprite. Preserve exactly the target hamster's identity, caramel head/back patches, ivory cheeks and belly, round pink ears, tiny pink nose, shiny black eyes, soft blush, very short limbs, chubby merged head/body, soft watercolor fur, thin brown contour. Change the rigid straight-on seated pose into a compact three-quarter standing pose turned toward viewer-left about 35 degrees. Place a small round blue-rim cream-face alarm clock beside the LEFT hip, one front paw gently resting on its top/side, other paw lifted in a small reminder gesture. The clock is at the side, not covering the whole belly. Slight head tilt toward clock, warm alert smile, glossy eyes visible. Feet small and planted, no huge feet facing camera. Full body isolated with generous transparent margins: square canvas, same apparent body scale as target, center x=50 percent, foot baseline y=90 percent, content inside x=12..88 percent y=12..90 percent. No scenery, floor shadow, UI, badges, symbols, motion lines, text, labels, border fringe or checkerboard art. Actual RGBA transparent background. Do not crop the reference or create a sheet of variants.
```

### lying-v2-master.png

源输出：C:\Users\13959\.codex\generated_images\01a11476-ef01-7151-a597-216d15481672\exec-f27bf699-2b86-481a-ab5e-acbcd2d0b2f5.png

```text
Use case identity-preserve. Target Image 1 is the current Tuantuan lying sprite. Image 2 is the approved 03 character reference: use ONLY the small 'lying down' character in its upper-right action area, absolutely none of its UI. Redraw ONE production sprite of exactly the same cream/caramel hamster lying relaxed in a clearly lateral three-quarter view, head pointing to viewer-left, face tilted slightly toward us, cheek and chin resting on tucked tiny forepaws, big rounded rump to viewer-right. The near eye visible fully, far eye only partially visible due to perspective; small soft W smile, short ears, muted pink blush. Keep same fur patch pattern, soft fine watercolor fur and thin warm brown contour, compact hamster anatomy with no long tail, no clothing. This pose must have a LOW horizontal silhouette, not a front view face on a mound: visible profile cheek and long curved back, total visible height about 55 percent of standing hamster height. Square canvas, character horizontally centered, full body and feet visible, ground baseline at y=90 percent, visible body inside x=10..90 percent and y=42..90 percent. Genuine transparent alpha, no floor/shadow/background, no text, icon, question mark, motion line, UI or poster. Newly render, do not crop poster.
```


所有调用均使用内置工具，`transparent_background: true`；没有使用 API key 或 CLI fallback。日期为 2026-10-07。下面记录传入工具的最终提示内容，图像路径的角色见每条说明。生成工具实际尺寸以 ASSETS.md 和文件为准。

## 1. 默认母版

输入：01-approved-design.png（角色风格基线）、03-character-reference.png（仅角色身体理解）。输出：idle-master.png。

```text
Use case: identity-preserve. Asset type: production transparent PNG desktop pet sprite, not a poster. Redraw ONE single full-body Tuantuan hamster from the approved first reference, matching the character exactly; use third character reference solely to understand anatomy. Creamy warm light caramel head and back, ivory-white lower face cheeks belly, subtle brown back patches, short tiny limbs, round compact silhouette, large dark glossy bead eyes, tiny pink nose, small W-shaped closed happy mouth, round pink inner ears, soft pink cheek blush, gentle fine painted fur, clean brown contour, charming 2D watercolor illustration. Neutral standing frontal pose, paws curled next to belly, feet on same baseline, no prop. Preserve the approved hamster's chubby proportions (body and head merge, very short legs), warm muted palette and gentle expression. Production master, crisp at 140 pixel display: 1024x1024 square RGBA, hamster centered horizontally, full body from ears to feet fits inside x=190..834 y=140..886, generous completely TRANSPARENT empty background. Actual alpha, no colored background, no white rectangle, no checkerboard art, no scenery, no text, no labels, no badge, no hearts, no motion lines, no cast floor shadow. All reference poster UI/photos/layout are excluded; this must be newly rendered transparent character artwork, not a crop.
```

## 2. 表情和静态姿态 atlas

输入：idle-master.png。输出：expressions-atlas.png。

```text
Use case identity-preserve. Make one production SPRITE ATLAS image from this existing character master. Preserve exactly this chubby cream-and-caramel Tuantuan hamster, fur patches, enormous rounded cheeks, short paws and feet, glossy black eyes, pink ears/nose/cheeks, delicate brown outline and soft painterly fur. No different characters. 2048x1536 landscape image, strict 4 columns x 3 rows of equal 512x512 transparent cells, no visible grid. ONE full character per cell, centered, feet baseline same at 90% cell height, enough empty margins, characters fully inside their cells. Character apparent width about 360 pixels and standing height about 400 pixels within each 512 cell. Every hamster should have EXACT same body width and same head proportions. Row 1 left to right: (1) NEUTRAL standing front, paws at belly, open glossy eyes, small W smile; (2) BLINK same pose both eyes fully closed in relaxed curves, mouth unchanged; (3) HAPPY same pose, eyes closed joyful crescents and mouth open delighted with tiny pink tongue, paws slightly raised; (4) CONFUSED gentle tilted head 8 degrees, one eyebrow raised and one paw near cheek, slight unsure mouth. Row 2: (5) SURPRISED open round eyes and tiny O mouth, paws lifted; (6) ANGRY tiny knitted eyebrows, puffed cheek, paws down, cute mild annoyance; (7) SAD watery eyes, lower eyebrows and small downturned mouth, shoulders slightly slumped; (8) THINKING one paw resting against cheek, eyes glancing up, contemplative mouth. Row 3: (9) DROWSY eyes half closed, relaxed squat posture; (10) TALKING open mouth small smile, one paw in gentle explanatory gesture; (11) SLEEP asleep lying down horizontally with eyes peacefully closed and paws tucked, same color patches and head; (12) LYING AWAKE horizontal relaxed body, eyes open, chin on paws. This is a transparent game sprite atlas, not a poster: absolutely no text/labels/numbers, no symbols/hearts/question marks/Zs/tears external to face, no backgrounds, no cast shadows, no white blocks, no checkerboard pattern. Actual RGBA alpha. Preserve the referenced illustration style and character identity closely; make the expression changes visible at a 140px display size.
```

## 3. 运动和道具 atlas

输入：idle-master.png。输出：motions-atlas.png。

```text
Use case identity-preserve. Asset type: production character motion SPRITE ATLAS. From the supplied Tuantuan transparent character master create a strict 4 columns by 4 rows atlas of 16 separate full-body sprites. 2048x2048 square; each conceptual 512x512 cell holds exactly one sprite; nothing crosses a cell. Actual transparent alpha background with NO border fringe of any bright red/yellow/green chroma key color. Empty pixels pure transparency; clean soft fur edge. Same camera distance, same character scale in all cells. Preserve exact same cream-caramel color patches, broad white cheeks and belly, round pink ears and tiny nose, glossy black eyes, fat compact silhouette, short limbs, gentle 2D painted fur and brown outline. Center X and foot ground baseline 90% down each cell. No cast shadows, symbols, text, labels, badges or dividers. ROW 1 is four-frame jump animation: (1) front view crouched compressed preparation, closed mouth, front paws slightly low; (2) push off upright, feet extended just above same baseline, paws spreading; (3) airborne cheerful apex with both paws raised high and legs tucked, face smiling, whole body about 55 pixels higher; (4) soft front view landing squat, feet on baseline, paws forward. ROW 2 is four-frame running animation facing right: (1) side view front right paw reaches forward and back paw pushes back; (2) compact contact pose with all four paws gathered below body; (3) front paw tucked and hind paws stretched back, slight airborne phase; (4) alternate contact with front paw down and hind paw reaching forward. Keep hamster short chunky, not long mouse, no long tail. ROW 3 is turning animation: (1) three-quarter front turning right, (2) right side profile, (3) three-quarter back facing right, (4) fully back view showing round brown back with subtle patches and tiny tail, tiny ears and feet visible. ROW 4 is four prop poses: (1) seated front holding a single striped sunflower seed with both tiny paws, (2) seated front holding a small blank cream paper note with paws clearly in front of its edges, (3) seated front holding a small blue-rim cream-face round alarm clock between paws, (4) seated front holding an open small blue-purple dictionary book with paws in front of cover edges. Props have no readable text. Every sprite isolated by generous transparent space. Distinct meaningful pose changes, not a repeated static image. This is newly rendered production sprite art, not UI or poster.
```

## 4. 清单道具

输入：运行图 hold-note.png。输出：checklist-master.png。

```text
Use case: precise-object-edit. Edit this production transparent desktop hamster sprite. Change ONLY the paper prop: replace the blank cream sheet with a pale mint clipboard checklist, three little teal square checkboxes with the first checked and three short light gray horizontal rule lines, no letters/text. Keep the paws in front of the clipboard side edges. Preserve the exact same seated cream-and-caramel chubby hamster identity, face, eyes, ears, blush, fur patches, body proportions, posture and watercolor line style. Clean warm brown edges, no bright color halo. Actual transparent alpha background, no backdrop or shadow, no badge, no caption, no grid. Single full-body centered sprite with generous transparent margin and fully visible feet. 512x512 square composition.
```
