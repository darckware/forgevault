import { describe, expect, it } from "vitest";
import { ApiError } from "@/lib/api";
import { formatLoginError } from "./LoginPage";

describe("formatLoginError", () => {
  it("maps known backend error codes to friendly Portuguese messages", () => {
    expect(formatLoginError(new ApiError("Unauthorized", 401, { error: "invalid_credentials" }))).toContain(
      "Email/usuário ou senha inválidos",
    );
    expect(formatLoginError(new ApiError("Unauthorized", 401, { error: "account_disabled" }))).toContain("desativada");
    expect(formatLoginError(new ApiError("Unauthorized", 401, { error: "recaptcha_failed" }))).toContain("reCAPTCHA");
    expect(formatLoginError(new ApiError("Unauthorized", 401, { error: "invalid_mfa_code" }))).toContain("6 dígitos");
  });

  it("maps HTTP 429 and 5xx errors gracefully", () => {
    expect(formatLoginError(new ApiError("Too Many Requests", 429, {}))).toContain("Muitas tentativas");
    expect(formatLoginError(new ApiError("Bad Gateway", 502, {}))).toContain("temporariamente indisponível");
    expect(formatLoginError(new Error("network down"))).toContain("Verifique sua conexão");
  });
});
