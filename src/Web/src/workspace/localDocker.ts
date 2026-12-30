import { createContext, useContext } from 'react'

/** Whether Packboat runs containers on its own machine. Only a development setup does. Elsewhere, what needs it is left out. */
export const LocalDocker = createContext(false)
export const useLocalDocker = () => useContext(LocalDocker)
