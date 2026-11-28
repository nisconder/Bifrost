import React from 'react';
import ReactDOM from 'react-dom/client';
import './styles/tokens.css';
import './styles/optical-glass.css';
import { bindKernelStores } from '@/contracts';
import { useOSStore, useSceneStore } from '@/store';
import { App } from './App';

// Bind Codex's real Zustand kernel stores before mounting React tree
bindKernelStores(useOSStore, useSceneStore);

ReactDOM.createRoot(document.getElementById('root')!).render(
  <React.StrictMode>
    <App />
  </React.StrictMode>,
);
