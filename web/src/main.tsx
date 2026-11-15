import { createRoot } from 'react-dom/client'
import { App } from './App'
import '@fontsource-variable/dm-sans'
import './styles.css'
import './diagnostics.css'

const root = document.getElementById('root')

if (root) createRoot(root).render(<App />)
