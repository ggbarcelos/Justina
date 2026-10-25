const { chromium } = require("playwright");

async function main() {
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
