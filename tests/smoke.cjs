const assert = require("node:assert/strict");
const fs = require("node:fs/promises");
const path = require("node:path");
const { pathToFileURL } = require("node:url");
const { chromium } = require("playwright");

// Frame Studio writes stored ZIP entries. Compare their PNG payloads to the
// exact preview pixels using small originals that fit at native resolution.
function pngEntries(archive) {
  const entries = new Map();
  let pos = 0;
  while (archive.readUInt32LE(pos) === 0x04034b50) {
    assert.equal(archive.readUInt16LE(pos + 8), 0);
    const size = archive.readUInt32LE(pos + 18);
    const nameEnd = pos + 30 + archive.readUInt16LE(pos + 26);
    const data = nameEnd + archive.readUInt16LE(pos + 28);
    const name = archive.toString("utf8", pos + 30, nameEnd);
    entries.set(name, archive.subarray(data, data + size));
    pos = data + size;
  }
  return entries;
}

async function run() {
  const browser = await chromium.launch({ executablePath: process.env.FRAME_STUDIO_BROWSER, chromiumSandbox: true });
  try {
    const page = await browser.newPage({ viewport: { width: 1250, height: 900 }, acceptDownloads: true });
    const errors = [];
    page.on("pageerror", error => errors.push(error.message));
    await page.context().setOffline(true);
    await page.goto(pathToFileURL(path.join(__dirname, "..", "FrameStudio.html")).href);
    const files = await page.evaluate(() => {
      function draw(width, height, paint) {
        const canvas = document.createElement("canvas");
        canvas.width = width;
        canvas.height = height;
        paint(canvas.getContext("2d"));
        return canvas.toDataURL().split(",")[1];
      }
      return {
        frame: draw(400, 300, ctx => {
          ctx.strokeStyle = "#344866";
          ctx.lineWidth = 16;
          ctx.strokeRect(0, 0, 400, 300);
          ctx.fillStyle = "#172333";
          ctx.fillRect(19, 267, 75, 14);
        }),
        photo: draw(400, 300, ctx => {
          const fill = ctx.createLinearGradient(0, 0, 400, 300);
          fill.addColorStop(0, "#177cb1");
          fill.addColorStop(1, "#fbab25");
          ctx.fillStyle = fill;
          ctx.fillRect(0, 0, 400, 300);
        }),
        logo: draw(68, 34, ctx => {
          ctx.fillStyle = "#bd1588";
          ctx.fillRect(0, 0, 68, 34);
        })
      };
    });
    function png(name, data) {
      return { name, mimeType: "image/png", buffer: Buffer.from(data, "base64") };
    }
    async function settle() {
      await page.evaluate(() => new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(resolve))));
    }
    async function select(index) {
      await page.locator("#strip .photo-tile").nth(index).locator("button").first().click();
      await page.waitForFunction(i => cache?.url === photos[i].url, index);
      await settle();
    }
    async function previewPng() {
      await settle();
      const data = await page.locator("#preview").evaluate(canvas => canvas.toDataURL().split(",")[1]);
      return Buffer.from(data, "base64");
    }
    await page.locator("#frameFile").setInputFiles(png("frame.png", files.frame));
    await page.waitForFunction(() => frame?.slot && !busy);
    await page.locator("#photoFile").setInputFiles([png("first.png", files.photo), png("second.png", files.photo)]);
    await page.waitForFunction(() => !document.getElementById("review").disabled, null, { timeout: 60000 });
    await page.locator("#review").click();
    await page.locator("#flaggedOnly").check();
    await page.waitForFunction(() => document.querySelectorAll("#reviewGrid canvas").length === 2);
    assert.match(await page.locator("#reviewCount").textContent(), /2 of 2/);
    await page.locator('#reviewGrid button[title="first.png"]').click();
    await page.locator('#cropBox [data-edge="left"]').press("Shift+ArrowRight");
    await page.locator("#cancelCrop").click();
    assert.equal(await page.locator("#fit").inputValue(), "auto");
    await page.locator('#reviewGrid button[title="first.png"]').click();
    const handle = await page.locator('#cropBox [data-edge="top"]').boundingBox();
    const x = handle.x + handle.width / 2, y = handle.y + handle.height / 2;
    await page.mouse.move(x, y);
    await page.mouse.down();
    await page.mouse.move(x, y + 36, { steps: 3 });
    await page.mouse.up();
    await page.locator("#applyCrop").click();
    await page.locator("#closeReview").click();
    assert.equal(await page.locator("#fit").inputValue(), "manual");
    const manuallyCropped = await previewPng();
    await page.locator("#editCrop").click();
    await page.locator("#cropAuto").click();
    await page.waitForFunction(() => document.getElementById("fit").value === "auto");
    assert(!manuallyCropped.equals(await previewPng()), "Dragging the crop edge must change the render");

    await page.locator('[data-tab="logo"]').click();
    await page.locator("#logoFile").setInputFiles(png("logo.png", files.logo));
    await page.locator("#position").selectOption("tl");
    await page.locator("#badgeText").fill("Workshop");
    await page.locator("#scope").selectOption("photo");
    await page.locator("#position").selectOption("br");
    await page.locator("#badgeText").fill("الورشة");
    await page.locator("#badgeMode").selectOption("manual");
    await page.locator("#badgeDetail summary").click();
    await page.waitForFunction(() => document.querySelector("#badgeProof canvas").height !== 150);
    const first = await previewPng();
    await select(1);
    await page.locator('[data-tab="logo"]').click();
    assert.equal(await page.locator("#position").inputValue(), "tl");
    assert.equal(await page.locator("#badgeText").inputValue(), "Workshop");
    const second = await previewPng();
    assert(!first.equals(second), "Only the first photo should have local edits");
    const download = page.waitForEvent("download");
    await page.locator("#save").click();
    const entries = pngEntries(await fs.readFile(await (await download).path()));
    assert.equal(entries.size, 2);
    assert.deepEqual(entries.get("first_framed.png"), first);
    assert.deepEqual(entries.get("second_framed.png"), second);
    await select(0);
    await page.locator('[data-tab="logo"]').click();
    await page.locator("#inherit").click();
    assert.deepEqual(await previewPng(), second);
    await page.locator("#strip .remove-tile").first().click();
    assert.equal(await page.locator("#strip .photo-tile").count(), 1);
    await page.locator("#undoPhoto").click();
    assert.equal(await page.locator("#strip .photo-tile").count(), 2);
    assert.deepEqual(errors, []);
    console.log("Passed offline review, crop, overlay scope, badge, preview/export parity and remove/undo.");
  } finally {
    await browser.close();
  }
}
run().catch(error => { console.error(error); process.exitCode = 1; });
