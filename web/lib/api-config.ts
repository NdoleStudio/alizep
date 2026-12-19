export function validateApiUrl(value: string | undefined): string {
  const message =
    "Configure NEXT_PUBLIC_API_URL with an absolute HTTPS API URL (HTTP is allowed only on loopback).";
  if (!value || value.trim() !== value) throw new Error(message);
  let url: URL;
  try {
    url = new URL(value);
  } catch {
    throw new Error(message);
  }
  const local = ["localhost", "127.0.0.1", "[::1]"].includes(url.hostname);
  if (
    (url.protocol !== "https:" && !(url.protocol === "http:" && local)) ||
    url.username ||
    url.password ||
    value.includes("?") ||
    value.includes("#")
  )
    throw new Error(message);
  return url.toString().replace(/\/+$/, "");
}
