import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import favicon from "../../public/favicon.svg";
import { GuestApp } from "./GuestApp";
import "./guest.css";

const icon = document.querySelector<HTMLLinkElement>('link[rel="icon"]');
if (icon) icon.href = favicon;

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <GuestApp />
  </StrictMode>,
);
