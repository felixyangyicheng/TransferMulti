pipeline {
    agent any

    environment {
        PROJECT_DIR = 'TransferMulti.srv'
        GITHASH = 'dev'
    }

    stages {
        stage('Checkout Code') {
            steps {
                echo "--------------- Récupération du code ---------------"
                checkout scm  // Récupère le code du contrôle de source Jenkins
                dir(env.PROJECT_DIR) {
                    // Maintenant dans le contexte du dépôt Git
                    script {
                        env.GITHASH = sh(
                            script: 'git rev-parse --short HEAD',
                            returnStdout: true
                        ).trim()
                    }
                    echo "Git Hash: ${GITHASH}"
                }
            }
        }

        stage('Unit Tests') {
            steps {
                echo "--------------- Tests unitaires (SDK .NET 11 conteneurisé) ---------------"
                // L'agent jenkins/jenkins:lts-jdk21 n'a pas le CLI dotnet : on execute la suite
                // de tests dans le meme SDK que le build d'image. Sans test vert, pas de build.
                sh '''
                    docker run --rm \
                      -v "$PWD:/src" \
                      -v tt-nuget-packages:/root/.nuget/packages \
                      -w /src \
                      mcr.microsoft.com/dotnet/sdk:11.0 \
                      dotnet test TransferMulti.sln --nologo -c Release
                '''
                // Les fichiers JS du client ne sont verifies par aucun build .NET :
                // controle syntaxique + contrat de hachage/normalisation base64 (tests/js).
                sh '''
                    docker run --rm \
                      -v "$PWD:/src" \
                      -w /src \
                      node:22-alpine \
                      sh -c "for f in TransferMulti.wasm/wwwroot/js/*.js TransferMulti.wasm/wwwroot/service-worker*.js TransferMulti.wasm/wwwroot/sw-registrator.js; do node --check \"\$f\" || exit 1; done && node tests/js/hash-contract.test.mjs"
                '''
            }
        }

        stage('Build Docker Image') {
            steps {
                echo "--------------- Construction de l'image Docker ---------------"
                // Contexte racine (voir Dockerfile : couches de dependances + config partagee)
                sh "docker build -f TransferMulti.srv/Dockerfile -t transfer_multi_srv:${GITHASH} ."
                sh "docker tag transfer_multi_srv:${GITHASH} transfer_multi_srv:latest"
            }
        }

        stage('Deploy Container') {
            steps {
                echo "--------------- Déploiement du conteneur (Blue/Green) ---------------"
                script {
                    def IMAGE = "transfer_multi_srv:latest"
                    def CONTAINER_PREFIX = "transfert_server"
                    def PORT_RANGE = (5000..5003)
                    def HEALTH_PATH = "/health"

                    def newPort = null
                    def oldContainer = null
                    def newContainer = null

                    echo "🔍 Recherche d'un port disponible (5000-5003)"

                    for (p in PORT_RANGE) {
                        // Filtre cote demon: correspondance exacte du port publie (le grep textuel
                        // pouvait matcher des noms de conteneur ou des ports voisins comme 50000/tcp).
                        def running = sh(
                            script: """
                                docker ps --filter status=running --filter publish=${p} --format '{{.Names}}'
                            """,
                            returnStdout: true
                        ).trim()

                        if (!running) {
                            newPort = p
                            break
                        }

                        if (running.split('\\s+')[0].startsWith(CONTAINER_PREFIX)) {
                            oldContainer = running.split('\\s+')[0]
                        }
                    }

                    if (newPort == null) {
                        error "❌ Tous les ports 5000-5003 sont occupés"
                    }

                    newContainer = "${CONTAINER_PREFIX}_${newPort}"

                    echo "🚀 Démarrage du nouveau conteneur ${newContainer} sur le port ${newPort}"

                    sh """
                        docker run -d \
                        --name ${newContainer} \
                        -p ${newPort}:80 \
                        ${IMAGE}
                    """

                    echo "⏳ Vérification de l'état de santé..."

                    def healthy = false
                    for (int i = 0; i < 10; i++) {
                        def health = sh(
                            script: """
                                curl -sf http://localhost:${newPort}${HEALTH_PATH} | grep -i 'healthy' || true
                            """,
                            returnStdout: true
                        ).trim()

                        if (health) {
                            healthy = true
                            break
                        }
                        sleep 3
                    }

                    if (!healthy) {
                        echo "❌ Échec du health check – rollback"
                        sh "docker rm -f ${newContainer}"
                        error "Déploiement annulé, ancien conteneur conservé"
                    }

                    echo "✅ Health check OK"

                    if (oldContainer) {
                        echo "🧹 Suppression de l'ancien conteneur ${oldContainer}"
                        sh "docker rm -f ${oldContainer}"
                    } else {
                        echo "ℹ️ Aucun ancien conteneur à supprimer"
                    }

                    echo "🎉 Déploiement réussi sur le port ${newPort}"
                }
            }
        }

        stage('Deploy Web (WASM client)') {
            steps {
                echo "--------------- Construction et deploiement du client Blazor WASM ---------------"
                sh "docker build -f TransferMulti.wasm/Dockerfile -t transfer_multi_wasm:${GITHASH} ."
                sh "docker tag transfer_multi_wasm:${GITHASH} transfer_multi_wasm:latest"
                // Hebergeur statique mono-place (Caddy) : le service worker PWA gere lui-meme
                // la montree de version côté client (UpdateAvailableDetector).
                sh '''
                    docker rm -f transfer_multi_wasm || true
                    docker run -d --name transfer_multi_wasm -p 8081:80 transfer_multi_wasm:latest
                '''
                sh '''
                    for i in $(seq 1 10); do
                        if curl -sf http://localhost:8081/ -o /dev/null; then
                            echo "✅ Client WASM servi sur 8081"
                            exit 0
                        fi
                        sleep 2
                    done
                    echo "❌ Le client WASM ne repond pas sur 8081" >&2
                    exit 1
                '''
            }
        }

        stage('AOT Trial (build only)') {
            options {
                // un echec AOT ne doit pas bloquer le deploiement R2R courant
                catchError()
            }
            steps {
                echo "--------------- Essai Native AOT: mesure de build, pas de deploiement ---------------"
                // Etape de veille: prouve que la variante AOT compile sur l'agent et mesure
                // taille/temps. Le deploiement reste sur l'image R2R tant que le smoke test
                // manuel (transfert relais + health) n'a pas ete fait avec cette image.
                sh '''
                    START=$(date +%s)
                    docker build -f TransferMulti.srv/Dockerfile.aot -t transfer_multi_srv_aot_trial .
                    echo "Duree build AOT: $(( $(date +%s) - START )) s"
                    docker images transfer_multi_srv_aot_trial
                    docker rmi transfer_multi_srv_aot_trial
                '''
            }
        }

        stage('Cleanup') {
            steps {
                echo "--------------- Nettoyage des ressources ---------------"
                sh 'docker image prune -f'
            }
        }
    }

    post {
        always {
            echo "--------------- État final des images Docker ---------------"
            sh 'docker images'
        }
    }
}
