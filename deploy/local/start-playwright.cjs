const { chromium } = require("playwright");

// Isolated origins let Chromium itself fetch successive releases of the published worker.
const http = require("node:http");
const https = require("node:https");
const fs = require("node:fs");
const {randomUUID} = require("node:crypto");

function startUpdateOrigin(upstream, port) {
  let version = "";
  let unavailable = false;
  const tls = {cert: fs.readFileSync("/test-tls/tls.crt"), key: fs.readFileSync("/test-tls/tls.key")};
  https.createServer(tls, (request, response) => {
    if (request.method === "POST" && ["/test/reset", "/test/fail", "/test/update"].includes(request.url)) {
      unavailable = request.url === "/test/fail";
      version = request.url === "/test/update" ? randomUUID() : "";
      response.end(version);
      return;
    }
    if (request.method !== "GET" || !request.url.startsWith("/") || request.url.startsWith("//")) {
      response.writeHead(400).end();
      return;
    }
    if (request.url === "/test/client") {
      response.writeHead(200, {"content-type": "text/html", "cache-control": "no-store"});
      response.end("<!doctype html><title>Service worker test client</title>");
      return;
    }
    if (request.url === "/service-worker.js" && unavailable) {
      response.writeHead(503, {"cache-control": "no-store"}).end();
      return;
    }
    http.get({hostname: upstream, path: request.url}, source => {
      response.writeHead(source.statusCode, {"content-type": source.headers["content-type"] || "application/octet-stream",
        "cache-control": "no-store"});
      if (request.url === "/service-worker-assets.js" && version) {
        source.pipe(response, {end: false});
        source.on("end", () => response.end("\nself.assetsManifest.version = " + JSON.stringify(version) + ";"));
      } else source.pipe(response);
    }).on("error", () => response.writeHead(502).end());
  }).listen(port, "0.0.0.0");
}

async function main() {
  startUpdateOrigin("dashboard", 3443);
  startUpdateOrigin("partner", 3444);
  const server = await chromium.launchServer({
    host: "0.0.0.0",
    port: 3000,
    wsPath: "/",
    args: ["--ignore-certificate-errors"],
  });

  const close = async () => {
    await server.close();
    process.exit(0);
  };
  process.once("SIGINT", close);
  process.once("SIGTERM", close);

  console.log(`Playwright browser server listening at ${server.wsEndpoint()}`);
}

main().catch((error) => {
  console.error("Failed to start the isolated Playwright browser server.", error);
  process.exitCode = 1;
});
