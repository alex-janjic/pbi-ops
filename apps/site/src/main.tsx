import { StrictMode } from "react"
import { createRoot } from "react-dom/client"
import "./app.css"
import { Site } from "./site"

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <Site />
  </StrictMode>
)
